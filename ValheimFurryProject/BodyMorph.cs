using System.Collections.Generic;
using UnityEngine;

namespace ValheimFurryProject;

internal static class BodyMorph
{
    internal const string Broad = "Furheim Build Broad";
    internal const string Slim = "Furheim Build Slim";
    private static readonly Dictionary<Mesh, Surface> Surfaces = new();

    internal static void Clear() => Surfaces.Clear();

    internal static void Prepare(GameObject prefab, Mesh? fur)
    {
        var body = prefab.GetComponentInChildren<SkinnedMeshRenderer>(true);
        bool male = prefab.name.EndsWith("_M", System.StringComparison.Ordinal);
        var toModel = body.transform.localToWorldMatrix;
        var surface = new Surface(body, toModel, male);
        Surfaces[body.sharedMesh] = surface;
        surface.AddShapes(body.sharedMesh, toModel, false);
        if (fur != null) surface.AddShapes(fur, toModel, false);
    }

    internal static void Fit(Mesh mesh, Matrix4x4 toModel, Mesh body)
    {
        Surfaces[body].AddShapes(mesh, toModel, true);
    }

    // Оси берём из исходной позы тела. У брони могут отсутствовать кости кисти и стопы.
    private readonly struct Limbs
    {
        private readonly Vector3 _elbow, _forearm, _hip, _knee, _hock, _toe;

        internal Limbs(string side, Transform[] bones, Matrix4x4[] poses, Matrix4x4 toModel)
        {
            Vector3 Joint(string part)
            {
                string name = side + part;
                int index = System.Array.FindIndex(bones, b => b != null && b.name == name);
                if (index < 0) throw new System.IO.InvalidDataException("Missing body joint " + name);
                return (toModel * poses[index].inverse).MultiplyPoint3x4(Vector3.zero);
            }

            _elbow = Joint("ForeArm");
            _forearm = Joint("Hand") - _elbow;
            _hip = Joint("UpLeg");
            _knee = Joint("Leg");
            _hock = Joint("Foot");
            _toe = Joint("ToeBase");
            if (_forearm.sqrMagnitude < .0001f || _hip.y <= _knee.y || _knee.y <= _hock.y)
                throw new System.IO.InvalidDataException("Invalid limb bind pose on " + side);
        }

        internal bool PositiveX => _elbow.x > 0f;

        internal Vector3 Deform(Vector3 p, float lateral, float height, Vector3 torso, float width)
        {
            // Расширяем каждую ногу вокруг её оси, сохраняя зазор между коленями и опору лапы.
            if (height < .92f)
            {
                var center = p.y < _knee.y
                    ? Vector3.Lerp(_hock, _knee, Mathf.InverseLerp(_hock.y, _knee.y, p.y))
                    : Vector3.Lerp(_knee, _hip, Mathf.InverseLerp(_knee.y, _hip.y, p.y));
                float x = p.x - center.x * Mathf.Clamp01(lateral / .07f);
                var leg = new Vector3(.20f * x, 0f, .18f * (p.z - center.z));
                // Ниже скакательного сустава лапа и обувь меняют только ширину.
                var paw = Vector3.right * (.12f * (p.x - _toe.x));
                leg = Vector3.Lerp(paw, leg, Ramp(height, .19f, .40f)) * Ramp(lateral, .28f, .16f);
                torso = Vector3.Lerp(leg, torso, Ramp(height, .64f, .92f));
            }
            torso *= Ramp(lateral, .50f, .19f);
            if (lateral <= .19f || height <= .58f) return torso;

            // Поперечное расширение не смещает ось наруча. За запястьем сводим его к нулю.
            var fromElbow = p - _elbow;
            float along = Vector3.Dot(fromElbow, _forearm) / _forearm.sqrMagnitude;
            var radius = fromElbow - along * _forearm;
            float arm = Ramp(lateral, .19f, .26f) * Ramp(height, .58f, .72f) *
                Ramp(along, -.51f, -.02f) * Ramp(radius.magnitude / width, .17f, .10f);
            return Vector3.Lerp(torso, radius * (.20f * Ramp(along, 1.38f, .74f)), arm);
        }
    }

    // Одна сетка поиска на модель. Совпадающие точки швов и подкладки получают один отступ.
    private sealed class Surface
    {
        private const float Cell = .055f;
        private readonly Dictionary<Vector3Int, List<int>> _cells = new();
        private readonly Vector3[] _points, _normals;
        private readonly Limbs _positive, _negative;
        private readonly float _width, _height, _depth;

        internal Surface(SkinnedMeshRenderer renderer, Matrix4x4 toModel, bool male)
        {
            _width = male ? 1.4f : 1f;
            _height = male ? 1.16f : 1f;
            _depth = male ? 1.26f : 1f;
            var body = renderer.sharedMesh;
            var bones = renderer.bones;
            var poses = body.bindposes;
            var left = new Limbs("Left", bones, poses, toModel);
            var right = new Limbs("Right", bones, poses, toModel);
            (_positive, _negative) = left.PositiveX ? (left, right) : (right, left);
            _points = body.vertices;
            _normals = body.normals;
            var normalMatrix = toModel.inverse.transpose;
            for (int i = 0; i < _points.Length; ++i)
            {
                _points[i] = toModel.MultiplyPoint3x4(_points[i]);
                _normals[i] = normalMatrix.MultiplyVector(_normals[i]).normalized;
                var cell = Vector3Int.FloorToInt(_points[i] / Cell);
                if (!_cells.TryGetValue(cell, out var indices)) _cells.Add(cell, indices = new List<int>());
                indices.Add(i);
            }
        }

        private Vector3 Clearance(Vector3 point, Vector3 offset, float margin)
        {
            if (margin == 0 || offset.sqrMagnitude < 1e-12f) return Vector3.zero;
            var center = Vector3Int.FloorToInt(point / Cell);
            float nearest = Cell * Cell;
            Vector3 normal = Vector3.zero;
            for (int x = -1; x <= 1; ++x)
            for (int y = -1; y <= 1; ++y)
            for (int z = -1; z <= 1; ++z)
            {
                if (!_cells.TryGetValue(center + new Vector3Int(x, y, z), out var indices)) continue;
                foreach (int i in indices)
                {
                    float distance = (point - _points[i]).sqrMagnitude;
                    if (distance >= nearest) continue;
                    nearest = distance;
                    normal = _normals[i];
                }
            }
            return normal * (margin * Mathf.Clamp01(offset.magnitude / .006f));
        }

        internal void AddShapes(Mesh mesh, Matrix4x4 toModel, bool armor)
        {
            if (mesh.GetBlendShapeIndex(Broad) >= 0) return;
            var toMesh = toModel.inverse;
            var vertices = mesh.vertices;
            var broad = new Vector3[vertices.Length];
            var slim = new Vector3[vertices.Length];
            for (int i = 0; i < vertices.Length; ++i)
            {
                var p = toModel.MultiplyPoint3x4(vertices[i]);
                float x = Mathf.Abs(p.x) / _width, height = p.y / _height;
                var torso = new Vector3(.18f * p.x, 0f, .15f * (p.z + .016f * _depth));
                var side = p.x > 0 ? _positive : _negative;
                var offset = side.Deform(p, x, height, torso, _width) *
                    (Ramp(height, 1.49f, 1.30f) * Ramp(-p.z / _depth, .45f, .20f));
                float margin = .0015f + .0007f * Mathf.Max(Ramp(x, .20f, .27f), Ramp(height, .91f, .60f));
                var clearance = armor ? Clearance(p, offset, margin * Ramp(height, .19f, .32f)) : Vector3.zero;
                broad[i] = toMesh.MultiplyVector(offset + clearance);
                slim[i] = toMesh.MultiplyVector(-offset + clearance);
            }
            mesh.AddBlendShapeFrame(Broad, 100f, broad, null, null);
            mesh.AddBlendShapeFrame(Slim, 100f, slim, null, null);
        }
    }

    private static float Ramp(float value, float start, float end) =>
        Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start, end, value));

    internal static void Apply(Transform root, SkinnedMeshRenderer body, BodyProportions proportions)
    {
        root.localScale = Vector3.one * proportions.Scale;
        var mesh = body.sharedMesh;
        body.SetBlendShapeWeight(mesh.GetBlendShapeIndex(Broad), Mathf.Max(0, proportions.Mass));
        body.SetBlendShapeWeight(mesh.GetBlendShapeIndex(Slim), Mathf.Max(0, -proportions.Mass));
    }
}
