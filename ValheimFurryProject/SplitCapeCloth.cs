using System;
using System.Collections.Generic;
using MagicaCloth2;
using UnityEngine;

namespace ValheimFurryProject;

// Спинка и две полы BoneCloth. Оболочка, подкладка и торцы используют одни и те же кости.
internal sealed class SplitCapeCloth : MonoBehaviour
{
    private const int Columns = 4, Rows = 6;
    private const int BackColumns = 5, BackRows = 5;
    private const int HalfWidth = 8;
    private const float MeshToMetres = 100f;
    private readonly List<MagicaCloth> _panels = new(3);
    private readonly (Transform guide, Transform skin, Vector3 rest)[] _back = new (Transform, Transform, Vector3)[BackColumns * BackRows];
    private readonly List<(Transform proxy, Transform start, Transform end)> _capsules = new();
    private bool _male;
    private Vector3 Pivot => new(0, BackDepth[BackRows], BackHeight(BackRows));
    private float ClearanceScale => _male ? 1.24f : 1f;
    private readonly Transform[,] _inside = new Transform[2, Rows];
    private readonly Transform[,] _hem = new Transform[2, Columns];
    private readonly Transform[] _tail = new Transform[4], _hinges = new Transform[2];
    private SkinnedMeshRenderer _cape = null!;
    private Transform _instance = null!;
    private Transform _backstop = null!;
    private GameObject? _rig, _middle, _shoulders;
    private GameObject? _simulation;
    private Action? _applySkin;
    private int _crouch;
    private float _limit = 1f;
    private bool _reset = true, _ready;

    internal void Bind(SkinnedMeshRenderer cape, Transform instance, bool male)
    {
        _male = male;
        _cape = cape;
        _instance = instance;
        _crouch = cape.sharedMesh.GetBlendShapeIndex("Crouch Knees");
    }

    internal bool Pose(float seatLimit)
    {
        if (!enabled || _crouch < 0) return false;
        _limit = seatLimit * (1f - Mathf.Clamp01(_cape.GetBlendShapeWeight(_crouch) * .01f));
        return _ready;
    }

    internal void Suspend() => _reset = true;
    private void OnDisable()
    {
        Suspend();
        if (_simulation != null && MagicaManager.IsPlaying())
            MagicaManager.OnPostSimulation += PauseIfHidden;
    }

    private void PauseIfHidden()
    {
        MagicaManager.OnPostSimulation -= PauseIfHidden;
        if (_simulation != null && !isActiveAndEnabled) _simulation.SetActive(false);
    }

    private void OnDestroy() => Release();

    internal void Release()
    {
        enabled = false;
        _ready = false;
        _applySkin = null;
        MagicaManager.OnPostSimulation -= PauseIfHidden;
        MagicaManager.OnPostSimulation -= FinishPose;
        var simulation = _simulation;
        var rig = _rig;
        var middle = _middle;
        var shoulders = _shoulders;
        _simulation = null;
        _rig = _middle = _shoulders = null;
        _panels.Clear();
        _capsules.Clear();
        if (simulation == null && rig == null) return;
        // При смене экипировки в LateUpdate Magica ещё пишет в кости. Даже Destroy
        // немедленно вызывает OnDisable и меняет таблицу команд, занятую заданием.
        if (MagicaManager.IsPlaying()) MagicaManager.OnPostSimulation += DisposeAfterSimulation;
        else DisposeAfterSimulation();

        void DisposeAfterSimulation()
        {
            MagicaManager.OnPostSimulation -= DisposeAfterSimulation;
            if (simulation != null) BeastBodyRig.DestroyOwnedObject(simulation);
            if (shoulders != null) BeastBodyRig.DestroyOwnedObject(shoulders);
            if (middle != null) BeastBodyRig.DestroyOwnedObject(middle);
            if (rig != null) BeastBodyRig.DestroyOwnedObject(rig);
        }
    }

    private void Fallback(string reason)
    {
        Plugin.Log.LogWarning($"[SplitCapeCloth] {reason}. Using cape sweep.");
        Release();
    }

    // Magica запускает расчёт перед LateUpdate. Здесь применяем позу и коллайдеры
    // последнего завершённого кадра, пока задания симуляции ещё не запущены.
    private void Update()
    {
        if (!enabled) return;
        bool visible = _cape.enabled && !_cape.forceRenderingOff && _cape.gameObject.activeInHierarchy;
        if (_rig == null)
        {
            if (!visible) return;
            if (!MagicaManager.IsPlaying()) { Fallback("Magica Cloth is unavailable"); return; }
            if (!Build()) return;
        }

        if (visible && !_simulation!.activeSelf) _simulation.SetActive(true);
        if (!_ready)
        {
            bool running = true;
            foreach (var panel in _panels)
            {
                var result = panel.Process.Result;
                if (result.IsError() || result.IsCancel())
                {
                    Fallback($"{panel.name} build failed ({result.GetResultString()})");
                    return;
                }
                running &= panel.IsValid() && panel.Process.IsRunning();
            }
            if (!running) return;
            _applySkin!();
            _applySkin = null;
            _ready = true;
            MagicaManager.OnPostSimulation += FinishPose;
            Plugin.Log.LogInfo($"[SplitCapeCloth] {_cape.name} back and split panels running on {_instance.name}.");
        }
        foreach (var hinge in _hinges) hinge.localRotation = Quaternion.identity;
        bool simulate = visible && _limit > 0f;
        if (simulate) SyncCapsules();
        else if (_panels[0].enabled)
            foreach (var point in _back) point.skin.localPosition = Vector3.zero;
        foreach (var panel in _panels)
        {
            if (panel.enabled != simulate) panel.enabled = simulate;
            if (!simulate) continue;
            if (!Mathf.Approximately(panel.SerializeData.blendWeight, _limit))
            {
                panel.SerializeData.blendWeight = _limit;
                panel.SetParameterChange();
            }
            if (_reset || Time.deltaTime > .25f) panel.ResetCloth();
        }
        _reset = !simulate;
    }

    private bool Build()
    {
        var mesh = _cape.sharedMesh;
        var bones = _cape.bones;
        int spine = Array.FindIndex(bones, b => b.name == "Spine");
        int middle = Array.FindIndex(bones, b => b.name == "Spine1");
        int shoulders = Array.FindIndex(bones, b => b.name == "Spine2");
        if (spine < 0 || middle < 0 || shoulders < 0 || _crouch < 0 || !mesh.isReadable)
        {
            Fallback($"Missing spine, crouch shape or readable skin on {mesh.name}");
            return false;
        }
        var vertices = mesh.vertices;
        var cells = mesh.uv2;
        var grid = new Vector3[BackRows + Rows + 1, 2 * HalfWidth + 1];
        var weights = mesh.boneWeights;
        var poses = mesh.bindposes;
        int first = bones.Length;
        int backStart = first + 2 * Rows * Columns;
        if (cells.Length != vertices.Length || !MapCloth())
        {
            Fallback($"Unexpected cloth layout on {mesh.name}");
            return false;
        }

        // Матрица покоя переносит сетку из координат FBX в Spine даже при надевании на бегу.
        _rig = Frame("__Furheim_CapeCloth", spine);
        _middle = Frame("__Furheim_CapeMiddle", middle);
        _shoulders = Frame("__Furheim_CapeShoulders", shoulders);
        var root = _rig.transform;
        // Игрок может исчезнуть прямо во время расчёта. В скелете живут только кости,
        // компоненты Magica выключаются отдельно после завершения заданий.
        _simulation = new GameObject("__Furheim_CapeSimulation");
        DontDestroyOnLoad(_simulation);
        _simulation.SetActive(false);
        var colliders = new List<ColliderComponent>();
        var back = new GameObject("__Furheim_Cape_Back");
        back.transform.SetParent(_simulation.transform, false);
        back.transform.localPosition = Vector3.up * (_male ? .306f : .19f);
        colliders.Add(back.AddComponent<MagicaPlaneCollider>());
        if (!Capsule("LeftUpLeg", "RightUpLeg", .115f) ||
            !Capsule("LeftUpLeg", "LeftLeg", .093f) || !Capsule("RightUpLeg", "RightLeg", .093f) ||
            !Capsule("Tail", "Tail2", .037f, 0) || !Capsule("Tail2", "Tail3", .055f, 1) ||
            !Capsule("Tail3", "Tail4", .080f, 2) || !Capsule("Tail4", "Tail5", .092f, 3))
        {
            Fallback($"Incomplete hip, thigh or tail chain on {_instance.name}");
            return false;
        }
        Array.Resize(ref bones, backStart + _back.Length);
        Array.Resize(ref poses, bones.Length);
        AddPanel("Left", -1, first);
        AddPanel("Right", 1, first + Columns * Rows);
        AddBack();
        SyncCapsules();
        _rig.SetActive(true);
        _middle.SetActive(true);
        _shoulders.SetActive(true);
        _simulation.SetActive(true);
        foreach (var panel in _panels)
        {
            if (panel.BuildAndRun()) continue;
            Fallback($"{panel.name} refused to start ({panel.Process.Result.GetResultString()})");
            return false;
        }
        _applySkin = () =>
        {
            mesh.bindposes = poses;
            mesh.boneWeights = weights;
            _cape.bones = bones;
        };
        return true;

        GameObject Frame(string name, int bone)
        {
            var frame = new GameObject(name);
            frame.SetActive(false);
            var t = frame.transform;
            t.SetParent(bones[bone], false);
            t.localPosition = poses[bone].MultiplyPoint3x4(Vector3.zero);
            t.localRotation = poses[bone].rotation;
            t.localScale = Vector3.one / MeshToMetres;
            return frame;
        }

        // UV2 из drape.cloth_uv переживает разбиение вершин при импорте FBX.
        // Только наружная сторона определяет крой. Подкладка и пряди следуют её узлам.
        bool MapCloth()
        {
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i] == Vector2.zero) continue;
                int column = Mathf.RoundToInt(cells[i].x * 16f) - HalfWidth;
                int code = Mathf.RoundToInt(cells[i].y * 32f);
                bool follower = code >= 16;
                int row = follower ? code - 16 : code;
                if (row < 1 || row > BackRows + Rows || Mathf.Abs(column) > HalfWidth) return false;
                if (!follower)
                {
                    var p = vertices[i] * MeshToMetres;
                    if (Mathf.Sign(p.x) * column < 0 || p.y < .14f) return false;
                    grid[row, column + HalfWidth] = p;
                }
                ref var w = ref weights[i];
                if (row <= BackRows)
                {
                    if (Mathf.Abs(column) == HalfWidth ||
                        w.boneIndex0 != (row == 1 ? shoulders : row == BackRows ? spine : middle)) return false;
                    float u = .5f + .5f * column / (HalfWidth - 1);
                    BindRow(ref w, backStart + row - 1, BackRows, BackColumns, u);
                }
                else
                {
                    if (column == 0 || w.boneIndex0 != spine || w.weight2 > 0) return false;
                    int start = column < 0 ? first : first + Columns * Rows;
                    float u = (Mathf.Abs(column) - 1f) / (HalfWidth - 1);
                    BindRow(ref w, start + row - BackRows - 1, Rows, Columns, u);
                }
            }
            for (int row = 1; row <= BackRows + Rows; row++)
            for (int c = -HalfWidth; c <= HalfWidth; c++)
            {
                if (row <= BackRows ? Mathf.Abs(c) == HalfWidth : c == 0) continue;
                if (grid[row, c + HalfWidth] == Vector3.zero) return false;
            }
            return true;
        }

        bool Capsule(string from, string to, float radius, int tailIndex = -1)
        {
            var start = BeastBodyPatch.FindExact(_instance, from);
            var end = BeastBodyPatch.FindExact(_instance, to);
            if (start == null || end == null || start.position == end.position) return false;
            if (tailIndex >= 0) _tail[tailIndex] = end;
            var proxy = new GameObject("__Furheim_Cape_" + from + "_" + to).transform;
            proxy.SetParent(_simulation.transform, false);
            var collider = proxy.gameObject.AddComponent<MagicaCapsuleCollider>();
            collider.direction = MagicaCapsuleCollider.Direction.Y;
            collider.alignedOnCenter = true;
            float span = Vector3.Distance(root.InverseTransformPoint(start.position), root.InverseTransformPoint(end.position));
            radius *= ClearanceScale;
            collider.SetSize(new Vector3(radius, radius, span + 2f * radius));
            colliders.Add(collider);
            _capsules.Add((proxy, start, end));
            return true;
        }

        MagicaCloth NewPanel(string side)
        {
            var panel = new GameObject("__Furheim_Cape_" + side);
            panel.transform.SetParent(_simulation.transform, false);
            var cloth = panel.AddComponent<MagicaCloth>();
            var data = cloth.SerializeData;
            data.clothType = ClothProcess.ClothType.BoneCloth;
            data.connectionMode = RenderSetupData.BoneConnectionMode.SequentialNonLoopMesh;
            data.updateMode = ClothUpdateMode.Normal;
            data.rootRotation = 0f;
            data.inertiaConstraint.teleportMode = InertiaConstraint.TeleportMode.Reset;
            data.inertiaConstraint.teleportDistance = 2f;
            data.motionConstraint.useMaxDistance = true;
            data.cullingSettings.cameraCullingMode = CullingSettings.CameraCullingMode.Off;
            cloth.DisableAutoBuild();
            _panels.Add(cloth);
            return cloth;
        }

        void AddBack()
        {
            var data = NewPanel("Upper").SerializeData;
            data.gravity = 3f;
            data.damping.value = .10f;
            data.radius.value = .009f;
            data.inertiaConstraint.worldInertia = .92f;
            data.angleRestorationConstraint.stiffness.SetValue(.075f, 1f, .25f);
            data.motionConstraint.maxDistance.SetValue(.115f, .10f, 1f);
            _backstop = new GameObject("__Furheim_Cape_ShoulderPlane").transform;
            _backstop.SetParent(_simulation.transform, false);
            data.colliderCollisionConstraint.mode = ColliderCollisionConstraint.Mode.Point;
            data.colliderCollisionConstraint.colliderList.Add(_backstop.gameObject.AddComponent<MagicaPlaneCollider>());
            for (int c = 0; c < BackColumns; c++)
            {
                float u = 2f * c / (BackColumns - 1) - 1f;
                var parent = _shoulders.transform;
                var previous = Vector3.zero;
                for (int r = 0; r <= BackRows; r++)
                {
                    var p = new Vector3(u * BackWidth[r], BackDepth[r], BackHeight(r));
                    var node = new GameObject($"Cape_Back_{c}_{r}").transform;
                    node.SetParent(parent, false);
                    node.localPosition = p - previous;
                    if (r == 0) data.rootBones.Add(node);
                    else
                    {
                        int i = c * BackRows + r - 1;
                        var skin = new GameObject($"Cape_Fold_{c}_{r}").transform;
                        skin.SetParent(r == 1 ? _shoulders.transform : r == BackRows ? root : _middle.transform, false);
                        _back[i] = (node, skin, p);
                        bones[backStart + i] = skin;
                        poses[backStart + i] = Matrix4x4.Scale(Vector3.one * MeshToMetres);
                    }
                    parent = node;
                    previous = p;
                }
            }
        }

        void AddPanel(string side, int sign, int offset)
        {
            var data = NewPanel(side).SerializeData;
            data.gravity = 4.5f;
            data.damping.value = .12f;
            data.radius.value = .019f;
            data.inertiaConstraint.worldInertia = .65f;
            data.motionConstraint.maxDistance.SetValue(.22f, .35f, 1f);
            data.colliderCollisionConstraint.mode = ColliderCollisionConstraint.Mode.Edge;
            data.colliderCollisionConstraint.colliderList.AddRange(colliders);
            int indexSide = sign < 0 ? 0 : 1;
            var hinge = _hinges[indexSide] = new GameObject("Cape_" + side).transform;
            hinge.SetParent(root, false);
            hinge.localPosition = Pivot;
            for (int c = 0; c < Columns; c++)
            {
                float u = c / (Columns - 1f);
                Transform parent = hinge;
                Vector3 previous = Pivot;
                for (int r = 0; r <= Rows; r++)
                {
                    int inner = r == 0 ? HalfWidth : HalfWidth + sign;
                    int outer = inner + sign * (HalfWidth - 1);
                    var p = Vector3.Lerp(grid[BackRows + r, inner], grid[BackRows + r, outer], u);
                    var node = new GameObject($"Cape_{side}_{c}_{r}").transform;
                    node.SetParent(parent, false);
                    node.localPosition = p - previous;
                    if (r == 0) data.rootBones.Add(node);
                    else
                    {
                        int index = offset + c * Rows + r - 1;
                        if (c == 0) _inside[indexSide, r - 1] = node;
                        if (r == (c < 2 ? 5 : 4)) _hem[indexSide, c] = node;
                        bones[index] = node;
                        poses[index] = Matrix4x4.Translate(-p) * Matrix4x4.Scale(Vector3.one * MeshToMetres);
                    }
                    parent = node;
                    previous = p;
                }
            }
            // Одинаковый обход на обеих полах сохраняет направление нормали ограничителя.
            if (sign < 0) data.rootBones.Reverse();
        }
    }

    // Делим только основной вес. У плеча все четыре места могут быть заняты костями тела.
    private static void BindRow(ref BoneWeight w, int start, int rows, int columns, float u)
    {
        float position = u * (columns - 1);
        int left = Mathf.Min((int)position, columns - 2);
        float f = position - left;
        int a = start + left * rows;
        int b = a + rows;
        w.boneIndex0 = f < .5f ? a : b;
        if (w.weight3 > 0f) return;
        w.boneIndex3 = f < .5f ? b : a;
        w.weight3 = w.weight0 * Mathf.Min(f, 1f - f);
        w.weight0 -= w.weight3;
        if (w.weight3 > w.weight2)
        {
            (w.boneIndex2, w.boneIndex3) = (w.boneIndex3, w.boneIndex2);
            (w.weight2, w.weight3) = (w.weight3, w.weight2);
        }
        if (w.weight2 > w.weight1)
        {
            (w.boneIndex1, w.boneIndex2) = (w.boneIndex2, w.boneIndex1);
            (w.weight1, w.weight2) = (w.weight2, w.weight1);
        }
        if (w.weight1 > w.weight0)
        {
            (w.boneIndex0, w.boneIndex1) = (w.boneIndex1, w.boneIndex0);
            (w.weight0, w.weight1) = (w.weight1, w.weight0);
        }
    }

    private void SyncCapsules()
    {
        var root = _rig!.transform;
        _simulation!.transform.SetPositionAndRotation(root.position, root.rotation);
        _simulation.transform.localScale = root.lossyScale;
        var shoulder = _shoulders!.transform;
        _backstop.SetPositionAndRotation(shoulder.TransformPoint(BackstopOrigin), shoulder.rotation * BackstopSlope);
        foreach (var (proxy, start, end) in _capsules)
            proxy.SetPositionAndRotation((start.position + end.position) * .5f,
                Quaternion.FromToRotation(Vector3.up, end.position - start.position));
    }

    private void FinishPose()
    {
        if (!_ready || _reset || !isActiveAndEnabled || !_cape.enabled || _cape.forceRenderingOff || _limit <= 0f) return;
        // Переносим лишь отклонение ткани от плеч, сохраняя изгиб позвоночника.
        // Не даём складкам уйти внутрь спины или перекрыть вырез над хвостом.
        var shoulderSpace = _shoulders!.transform.worldToLocalMatrix;
        for (int i = 0; i < _back.Length; i++)
        {
            var (guide, skin, rest) = _back[i];
            var d = shoulderSpace.MultiplyPoint3x4(guide.position) - rest;
            d.y = Mathf.Max(0f, d.y);
            d.z = Mathf.Clamp(d.z, -.012f, .048f);
            int row = i % BackRows;
            if (row == BackRows - 1) d *= Mathf.Lerp(.6f, 1f, Mathf.Abs(rest.x) / BackWidth[BackRows]);
            skin.localPosition = d * BackResponse[row];
        }

        // Хвост меняет позу уже после чтения коллайдеров Magica. Поворачиваем полу
        // вокруг начала выреза, не растягивая ткань и не меняя состояние решателя.
        var local = _rig!.transform.worldToLocalMatrix;
        for (int side = 0; side < 2; side++)
        {
            int sign = side == 0 ? -1 : 1;
            float extra = 0f;
            for (int i = 0; i < _tail.Length; i++)
            {
                var q = local.MultiplyPoint3x4(_tail[i].position) - Pivot;
                // На широком участке хвоста оставляем запас под подкладку и торец.
                float radius = (.062f + .023f * i) * ClearanceScale;
                float distance = Mathf.Sqrt(q.x * q.x + q.z * q.z);
                if (q.z >= 0 || distance < .1f) continue;
                float angle = Mathf.Atan2(sign * q.x, -q.z) + Mathf.Asin(Mathf.Min(1f, radius / distance));
                for (int r = 0; r < Rows; r++)
                {
                    var p = local.MultiplyPoint3x4(_inside[side, r].position) - Pivot;
                    // При взмахе широкая пола может оказаться у следующего сегмента хвоста.
                    float reach = Mathf.Clamp01((.215f - Mathf.Abs(q.y - p.y) / ClearanceScale) / .10f);
                    if (reach <= 0f) continue;
                    float d = Mathf.Sqrt(p.x * p.x + p.z * p.z);
                    float separation = Mathf.Max(0, Mathf.Abs(d - distance) - .095f);
                    float edge = Mathf.Atan2(sign * p.x, -p.z) + separation * 2f;
                    extra = Mathf.Max(extra, (angle - edge) * reach);
                }
            }
            float turn = Mathf.Min(41f, extra * Mathf.Rad2Deg * 1.21f);
            _hinges[side].localRotation = Quaternion.AngleAxis(-sign * turn * _limit, Vector3.up);
            // Ниже хвоста возвращаем направление свободного края, рассчитанное Magica.
            var counter = Quaternion.AngleAxis(sign * turn * _limit, _rig.transform.up);
            for (int c = 0; c < Columns; c++)
            {
                var hem = _hem[side, c];
                hem.rotation = counter * hem.rotation;
            }
        }
    }

    // Ряды от плеч до начала разреза в координатах выкройки, без декоративного меха.
    private static readonly float[] FemaleWidth = { .176f, .151f, .1495f, .148f, .157f, .166f };
    private static readonly float[] FemaleDepth = { .142f, .166f, .1795f, .193f, .202f, .211f };
    private static readonly float[] MaleWidth = { .256f, .233f, .227f, .219f, .228f, .236f };
    private static readonly float[] MaleDepth = { .268f, .294f, .3125f, .3303f, .339f, .3452f };
    private float[] BackWidth => _male ? MaleWidth : FemaleWidth;
    private float[] BackDepth => _male ? MaleDepth : FemaleDepth;
    // Сглаживаем перепад основного веса между Spine2, Spine1 и Spine у выреза.
    private static readonly float[] BackResponse = { .85f, 1.15f, .85f, 1.05f, .55f };
    private Vector3 BackstopOrigin => new(0, _male ? .281f : .155f, BackHeight(1));
    private static readonly Quaternion BackstopSlope = Quaternion.AngleAxis(12f, Vector3.right);
    private float BackHeight(int row) => _male ? 1.583f - row * .063f : 1.350f - row * .051f;
}
