using System;
using System.IO;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace ValheimFurryProject;

internal sealed class FemaleDigitigradeLocomotion
{
    private const string LegacyAnimationRoot = "assets/valheim/fox/animations/";
    private const float JogStride = 2.253f;
    private const float LegacyJogStride = 2.025f;
    private const float SneakStride = 2.025f;
    // Два шага на каждую лапу за один полный взмах хвоста.
    private const float VelvetDistance = 2f * 1.56f;
    private const float MaleWalkDistance = 2f * 1.76f;
    private const float WalkingLeftContact = 8f / 31f;
    private static readonly string[] FemaleCorrectiveNames =
    {
        "Crouch Knees", "Crouch Contact", "Stride Knee L", "Stride Knee R", "Sneak Knee L",
        "Sneak Swing L", "Sneak Swing R", "Sneak Flex L", "Sneak Flex R", "Sneak Hock L", "Sneak Hock R",
        "Seat Hips", "Seat Knee L", "Seat Support", "Seat Bend L", "Seat Knee R", "Seat Thigh R"
    };
    private static readonly string[] DeerCorrectiveNames =
        [ ..FemaleCorrectiveNames, "Deer Seat Contact", "Deer Crouch Contact", "Deer Sneak Contact" ];
    private static readonly int Movement = Animator.StringToHash("Movement");
    // Боевые деревья базового слоя. У рыбалки тоже есть состояния со словом blocking.
    private static readonly int[] BlockStates = Array.ConvertAll(new[]
    {
        "One handed Blocking", "Unarmed Blocking", "Shield blocking", "Two handed blocking",
        "Two handed blocking 0", "Greatsword blocking", "Crossbow Blocking", "Dual Wield Blocking",
        "Staff Blocking", "Atgeir Blocking", "Battleaxe Blocking"
    }, Animator.StringToHash);
    private static readonly int Jump = Animator.StringToHash("Jump");
    private static readonly int JumpLoop = Animator.StringToHash("Jump Loop");
    private static readonly int Crouch = Animator.StringToHash("Crouch");
    private static readonly int SitDown = Animator.StringToHash("sit down");
    private static readonly int Seated = Animator.StringToHash("Emote_sit");
    private static readonly int StandUp = Animator.StringToHash("standup 0");
    private static readonly int ForwardSpeed = Animator.StringToHash("forward_speed");
    private static readonly int SideSpeed = Animator.StringToHash("sideway_speed");
    private static readonly int OnGround = Animator.StringToHash("onGround");
    private static ConfigEntry<bool>? _useCustomJog;
    private static ConfigEntry<bool>? _useJogPawRoll;
    private static ConfigEntry<bool>? _useSprintPawRoll;
    private static ConfigEntry<bool>? _useJumpPawRoll;
    private static ConfigEntry<bool>? _useBlockPawRoll;
    private static ConfigEntry<bool>? _useVelvet;
    private static ConfigEntry<bool>? _useMaleWalk;

    internal static void Init(ConfigFile config)
    {
        _useCustomJog = config.Bind("Movement", "UseCustomJog", false,
            "Use the authored forward jog for female digitigrade bodies. When disabled, follow Valheim's original jog.");
        _useJogPawRoll = config.Bind("Movement", "UseJogPawRoll", true,
            "Extend the paws in the air during Valheim's original female forward jog. The custom jog has its own paw motion.");
        _useSprintPawRoll = config.Bind("Movement", "UseSprintPawRoll", true,
            "Extend the paws in the air during Valheim's original female forward sprint.");
        _useJumpPawRoll = config.Bind("Movement", "UseJumpPawRoll", true,
            "Extend the paws of female digitigrade bodies during a jump and relax them before landing.");
        _useBlockPawRoll = config.Bind("Movement", "UseBlockPawRoll", true,
            "Plant the paws and roll them through each step while blocking on female and male digitigrade bodies.");
        _useVelvet = config.Bind("Movement", "UseVelvetWalk", true,
            "Use Velvet for female digitigrade bodies and cap deliberate walking at 1.30 m/s before movement modifiers.");
        _useMaleWalk = config.Bind("Movement", "UseMalePawWalk", true,
            "Use the Viking walk fitted to male digitigrade legs and paws at the original walk speed.");
    }

    internal sealed class Clips
    {
        internal readonly AnimationClip? Jog;
        internal readonly AnimationClip CrouchIdle;
        internal readonly AnimationClip Sneak;
        internal readonly AnimationClip? SitDown;
        internal readonly AnimationClip? StandUp;
        internal readonly bool IsLegacy;
        internal readonly bool IsMale;
        internal readonly string[] CorrectiveNames;

        internal Clips(AnimationClip? jog, AnimationClip crouchIdle, AnimationClip sneak,
            AnimationClip? sitDown, AnimationClip? standUp, bool isLegacy, string[]? maleCorrectives, bool deer = false)
        {
            Jog = jog;
            CrouchIdle = crouchIdle;
            Sneak = sneak;
            SitDown = sitDown;
            StandUp = standUp;
            IsLegacy = isLegacy;
            IsMale = maleCorrectives != null;
            CorrectiveNames = maleCorrectives ?? (deer ? DeerCorrectiveNames : FemaleCorrectiveNames);
        }
    }

    internal readonly struct Weights
    {
        internal readonly float Jog, CrouchIdle, Sneak, Phase, Walk;
        internal readonly AnimationClip? GroundPose;
        internal readonly float GroundWeight;
        internal float Total => Walk + Jog + CrouchIdle + Sneak + GroundWeight;

        internal Weights(float jog, float crouchIdle, float sneak, float phase, float walk = 0f)
        {
            Jog = jog;
            Walk = walk;
            CrouchIdle = crouchIdle;
            Sneak = sneak;
            Phase = phase;
        }

        internal Weights(AnimationClip groundPose, float phase, float weight)
        {
            GroundPose = groundPose;
            Phase = Mathf.Clamp01(phase);
            GroundWeight = weight;
        }
    }

    private struct StridePhase
    {
        internal Vector3 Position;
        internal Transform? Ground;
        internal float Phase;
        internal int Frame;
        internal bool Active;
    }

    private readonly Clips _clips;
    private readonly GameObject _root;
    private readonly SkinnedMeshRenderer _renderer;
    private readonly Transform _hips;
    private readonly Transform[] _bones;
    private readonly bool[] _upperBody;
    private readonly Quaternion[] _baseRotations;
    private readonly Quaternion[] _blendedRotations;
    private readonly int[] _correctives;
    private readonly bool[] _upperBodyCorrectives;
    private readonly float[] _blendedWeights;
    private readonly float _jogStride;
    private readonly Paw[] _paws;
    private readonly BlockingLeg[] _blockingLegs;
    private bool _jumpActive;
    private Vector3 _baseHips, _blendedHips;
    private StridePhase _jogPhase;
    private StridePhase _walkPhase;
    private float _lastWalkTime;
    private StridePhase _sneakPhase;
    private bool _applied;
    private bool _ownsSecondaryMotion;

    internal Clips SharedClips => _clips;
    internal AnimationClip? Walk { get; }
    internal bool WalkEnabled => Walk != null && (_clips.IsMale ? _useMaleWalk : _useVelvet)?.Value == true;
    internal bool VelvetEnabled => !_clips.IsMale && WalkEnabled;

    internal static Clips? Load(AssetBundle bundle) =>
        bundle.Contains(FemaleDigitigradeRig.CatalogPath)
            ? LoadClips(bundle, FemaleDigitigradeRig.AnimationRoot, isLegacy: false)
            : LoadClips(bundle, LegacyAnimationRoot, isLegacy: true);

    internal static Clips? LoadMale(AssetBundle bundle, string[] correctives) =>
        LoadClips(bundle, FemaleDigitigradeRig.MaleAnimationRoot, isLegacy: false, maleCorrectives: correctives);

    internal static Clips LoadDeer(AssetBundle bundle) =>
        LoadClips(bundle, FemaleDigitigradeRig.AnimationRoot, isLegacy: false, deer: true)
            ?? throw new InvalidDataException("Missing deer motions in species.bundle.");

    private static Clips? LoadClips(AssetBundle bundle, string root, bool isLegacy, string[]? maleCorrectives = null,
        bool deer = false)
    {
        bool male = maleCorrectives != null;
        string prefix = root + (male ? "fox02_" : deer ? "deer_" : "fox13_");
        var jog = male ? null : bundle.LoadAsset<AnimationClip>(prefix + "jogforward_b.anim");
        var crouch = bundle.LoadAsset<AnimationClip>(prefix + "crouchidle_b.anim");
        var sneak = bundle.LoadAsset<AnimationClip>(prefix + "sneakwalk_b.anim");
        var sitDown = bundle.LoadAsset<AnimationClip>(prefix + "sitdown.anim");
        var standUp = bundle.LoadAsset<AnimationClip>(prefix + "standup.anim");
        // Первый мужской каталог содержал только тело, полностью управляемое аниматором викинга.
        if (maleCorrectives is { Length: 0 })
        {
            if (crouch == null && sneak == null && sitDown == null && standUp == null) return null;
            throw new InvalidDataException($"Missing motion correctives in {FemaleDigitigradeRig.MaleCatalogPath}.");
        }
        if (isLegacy && jog == null && crouch == null && sneak == null && sitDown == null && standUp == null) return null;
        if (!male && !IsValid(jog, true))
            throw new InvalidDataException($"species.bundle requires a jogging loop in {root}.");
        if (!IsValid(crouch, true) || !IsValid(sneak, true))
            throw new InvalidDataException($"species.bundle requires both crouch idle and sneak loops in {root}.");
        if ((!isLegacy || sitDown != null || standUp != null) && (!IsValid(sitDown, false) || !IsValid(standUp, false)))
            throw new InvalidDataException($"Ground sitting requires both non-looping SitDown and StandUp clips in {root}.");
        return new Clips(jog, crouch!, sneak!, sitDown, standUp, isLegacy, maleCorrectives, deer);
    }

    internal static AnimationClip? LoadWalk(AssetBundle bundle, string model, Clips clips)
    {
        if (clips.IsLegacy) return null;
        string root = clips.IsMale ? FemaleDigitigradeRig.MaleAnimationRoot : FemaleDigitigradeRig.AnimationRoot;
        string asset = model switch
        {
            "deer_F" => "deer_velvet", "deer_M" => "stag_walk",
            "dragon_F" => "dragonf_velvet", "dragon_M" => "dragonm_walk",
            _ => clips.IsMale ? "fox02_walk" : "cat2_velvet"
        };
        string path = root + asset + ".anim";
        if (!bundle.Contains(path)) return null;
        var walk = bundle.LoadAsset<AnimationClip>(path);
        if (!IsValid(walk, true) || Mathf.Abs(walk.length - (clips.IsMale ? 2.2f : 2.4f)) > .0001f)
            throw new InvalidDataException($"Invalid walk for {model} at {path}.");
        return walk;
    }

    private static bool IsValid(AnimationClip? clip, bool loop) =>
        clip != null && clip.isLooping == loop && !clip.humanMotion && clip.length > 0f;

    internal static void ValidateBody(Mesh mesh, string[]? correctives = null)
    {
        if (mesh == null) throw new InvalidDataException("Digitigrade renderer has no body mesh.");
        // Мимика обязательна, но анимация движения не должна обнулять выражение лица.
        if (mesh.GetBlendShapeIndex("Mouth Open") < 0)
            throw new InvalidDataException($"Digitigrade mesh '{mesh.name}' is missing Mouth Open.");
        foreach (var name in correctives ?? FemaleCorrectiveNames)
            if (mesh.GetBlendShapeIndex(name) < 0)
                throw new InvalidDataException($"Digitigrade mesh '{mesh.name}' is missing {name}.");
    }

    private static void ValidateLegacyBody(Mesh mesh)
    {
        if (mesh == null || mesh.GetBlendShapeIndex("Crouch Knees") < 0 || mesh.GetBlendShapeIndex("Crouch Contact") < 0)
            throw new InvalidDataException("Legacy Fox animations require both crouch blend shapes.");
        int left = mesh.GetBlendShapeIndex("Stride Knee L");
        int right = mesh.GetBlendShapeIndex("Stride Knee R");
        int sneakLeft = mesh.GetBlendShapeIndex("Sneak Knee L");
        int hockLeft = mesh.GetBlendShapeIndex("Sneak Hock L");
        int hockRight = mesh.GetBlendShapeIndex("Sneak Hock R");
        if ((left < 0) != (right < 0) || (sneakLeft >= 0 && left < 0))
            throw new InvalidDataException("The stride knee blend shapes must be supplied as a pair.");
        if ((hockLeft < 0) != (hockRight < 0))
            throw new InvalidDataException("The sneak hock blend shapes must be supplied as a pair.");
    }

    internal FemaleDigitigradeLocomotion(Clips clips, GameObject root, SkinnedMeshRenderer renderer, AnimationClip? walk)
    {
        _clips = clips;
        Walk = walk;
        _root = root;
        _renderer = renderer;
        _hips = renderer.rootBone;
        _bones = _hips.GetComponentsInChildren<Transform>(true);
        _paws = clips.IsLegacy ? Array.Empty<Paw>() :
            [new Paw(_bones, "LeftToeBase"), new Paw(_bones, "RightToeBase")];
        _blockingLegs = Array.ConvertAll(_paws, p => new BlockingLeg(root.transform, p.Toe, renderer));
        var spine = Array.Find(_bones, bone => bone.name == "Spine");
        if (spine == null) throw new InvalidDataException("Digitigrade animations require Spine.");
        var mesh = renderer.sharedMesh;
        if (clips.IsLegacy) ValidateLegacyBody(mesh);
        else ValidateBody(mesh, clips.CorrectiveNames);
        // В старых наборах до MotionRelease шаг был короче, а форма опоры таза отсутствовала.
        _jogStride = clips.IsLegacy && mesh.GetBlendShapeIndex("Seat Support") < 0 ? LegacyJogStride : JogStride;
        var indices = Array.ConvertAll(clips.CorrectiveNames, mesh.GetBlendShapeIndex);
        _correctives = clips.IsLegacy ? Array.FindAll(indices, index => index >= 0) : indices;
        _upperBodyCorrectives = Array.ConvertAll(_correctives, index =>
        {
            string name = mesh.GetBlendShapeName(index);
            return name.StartsWith("Seat Elbow ", StringComparison.Ordinal) ||
                   name.StartsWith("Seat Upper Arm ", StringComparison.Ordinal);
        });
        _blendedWeights = new float[_correctives.Length];
        _upperBody = Array.ConvertAll(_bones, bone => bone.IsChildOf(spine));
        _baseRotations = new Quaternion[_bones.Length];
        _blendedRotations = new Quaternion[_bones.Length];
    }

    internal void RestoreBasePose()
    {
        foreach (var leg in _blockingLegs) leg.Restore();
        if (_applied)
        {
            for (int i = 0; i < _bones.Length; i++)
                _bones[i].localRotation = _baseRotations[i];
            _hips.localPosition = _baseHips;
            ClearCorrectives();
            _applied = false;
        }
        foreach (var paw in _paws) paw.Restore();
    }

    private sealed class Paw
    {
        private readonly Transform _toe;
        internal Transform Toe => _toe;
        private Quaternion _original;
        private bool _changed;

        internal Paw(Transform[] bones, string name)
        {
            _toe = Array.Find(bones, b => b.name == name)
                ?? throw new InvalidDataException($"Missing paw joint {name}.");
        }

        private float RunningRoll(Transform root, float sprint)
        {
            // На спринте пальцы ещё касаются земли при поднятом основании лапы.
            // При разгоне высота отрыва растёт быстрее высоты маха. Линейный порог уводит когти под пол.
            float height = root.InverseTransformPoint(_toe.position).y;
            float remaining = (1f - sprint) * (1f - sprint);
            float lift = 1f - remaining * remaining;
            float start = Mathf.Lerp(.045f, .140f, lift);
            if (height <= start) return 0f;
            float early = Mathf.InverseLerp(start, Mathf.Lerp(.155f, .390f, sprint), height);
            float main = Mathf.InverseLerp(Mathf.Lerp(.102f, .140f, lift), Mathf.Lerp(.266f, .390f, sprint), height);
            return .14f * Mathf.SmoothStep(0f, 1f, early) + .86f * Mathf.SmoothStep(0f, 1f, main);
        }

        internal void Extend(Transform root, float running, float sprint, float jump)
        {
            float roll = running > 0f ? running * RunningRoll(root, sprint) : 0f;
            if (jump > 0f)
                roll += jump * Clearance(_toe.position, .16f, .52f);
            var axis = _toe.position - _toe.parent.position;
            if (roll <= 0f) return;
            // Локальная ось Y направлена от основания пальцев к их кончикам.
            var align = Quaternion.FromToRotation(_toe.up, axis);
            _original = _toe.localRotation;
            _toe.rotation = Quaternion.Slerp(Quaternion.identity, align, roll) * _toe.rotation;
            _changed = true;
        }

        internal void Restore()
        {
            if (!_changed) return;
            _toe.localRotation = _original;
            _changed = false;
        }
    }

    // Те же слои, что у Character.s_groundRayMask.
    private static readonly int GroundMask = LayerMask.GetMask("Default", "static_solid", "Default_small",
        "piece", "terrain", "blocker", "vehicle");

    private static float Clearance(Vector3 point, float start, float full)
    {
        const float margin = .30f;
        if (!Physics.Raycast(point + Vector3.up * margin, Vector3.down, out var hit, full + margin,
                GroundMask, QueryTriggerInteraction.Ignore))
            return 1f;
        return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start, full, hit.distance - margin));
    }

    private void ApplyAirbornePaws(Animator animator)
    {
        int current = animator.GetCurrentAnimatorStateInfo(0).shortNameHash;
        bool blending = animator.IsInTransition(0);
        int next = blending ? animator.GetNextAnimatorStateInfo(0).shortNameHash : 0;
        // В Jump Loop можно попасть и при падении с уступа. Продолжаем только начатый прыжок.
        _jumpActive = current == Jump || next == Jump ||
            (_jumpActive && (current == JumpLoop || next == JumpLoop));
        if (!_jumpActive || _useJumpPawRoll?.Value != true) return;

        float mix = blending ? Mathf.Clamp01(animator.GetAnimatorTransitionInfo(0).normalizedTime) : 0f;
        float air = (current == Jump || current == JumpLoop ? 1f - mix : 0f) +
                    (next == Jump || next == JumpLoop ? mix : 0f);
        float movement = current == Movement ? 1f - mix : 0f;
        // Высота корня задаёт общее приземление, просвет каждой лапы учитывает склон и ступени.
        float forward = movement > 0f ? animator.GetFloat(ForwardSpeed) : 0f;
        float side = movement > 0f ? animator.GetFloat(SideSpeed) : 0f;
        ApplyPaws(forward, side, movement, air * Clearance(_root.transform.position, .04f, .60f));
    }

    private void ApplyPaws(float forward, float side, float movement, float jump)
    {
        float weight = 0f, sprint = 0f;
        if (!_clips.IsMale && movement > 0f && forward > 2f)
        {
            sprint = Mathf.InverseLerp(4f, 7f, forward);
            float jog = _useCustomJog?.Value != true && _useJogPawRoll?.Value == true ? JogWeight(forward, side) : 0f;
            float run = _useSprintPawRoll?.Value == true ? sprint * ForwardWeight(forward, side) : 0f;
            weight = movement * (jog + run);
        }
        if (weight > 0f || jump > 0f)
            foreach (var paw in _paws) paw.Extend(_root.transform, weight, sprint, jump);
    }

    private void ClearCorrectives()
    {
        foreach (int index in _correctives)
            _renderer.SetBlendShapeWeight(index, 0f);
    }

    internal bool Apply(Animator? animator, bool preserveUpperBody, Transform? ground, bool walking)
    {
        if (animator == null || !animator.isInitialized || animator.runtimeAnimatorController == null)
            animator = null;
        if (animator == null || !animator.GetBool(OnGround))
        {
            _jogPhase.Active = false;
            _walkPhase.Active = false;
            _sneakPhase.Active = false;
            if (animator != null && !_clips.IsMale && _paws.Length != 0) ApplyAirbornePaws(animator);
            else _jumpActive = false;
            return Apply(default, default, preserveUpperBody);
        }
        _jumpActive = false;
        float forward = animator.GetFloat(ForwardSpeed);
        float side = animator.GetFloat(SideSpeed);
        float transition = animator.IsInTransition(0) ? Mathf.Clamp01(animator.GetAnimatorTransitionInfo(0).normalizedTime) : 0f;
        bool useCustomJog = _useCustomJog?.Value == true;
        // При снятии режима ходьбы даём лапе время перейти в позу игрового бега.
        float walkBlend = WalkEnabled ? WalkBlend(walking, _walkPhase.Active, Time.time - _lastWalkTime) : 0f;
        var state = animator.GetCurrentAnimatorStateInfo(0);
        float movement = state.shortNameHash == Movement ? 1f - transition : 0f;
        bool allowBlock = _paws.Length != 0 && _useBlockPawRoll?.Value == true;
        var from = state;
        float incomingBlock = 0f;
        float outgoingBlock = allowBlock && Array.IndexOf(BlockStates, state.shortNameHash) >= 0 ? 1f - transition : 0f;
        // Игровой контроллер начинает выход из подъёма на 60%. Доигрываем остаток во время смешивания.
        float currentPhase = state.shortNameHash == StandUp
            ? Mathf.Lerp(state.normalizedTime, 1f, transition)
            : state.normalizedTime;
        var current = GetWeights(state.shortNameHash, currentPhase, forward, side, 1f - transition, useCustomJog, _clips, walkBlend > 0f);
        Weights next = default;
        if (transition > 0f)
        {
            state = animator.GetNextAnimatorStateInfo(0);
            if (state.shortNameHash == Movement) movement += transition;
            if (allowBlock && Array.IndexOf(BlockStates, state.shortNameHash) >= 0) incomingBlock = transition;
            // На выходе из подъёма в Movement ещё может остаться скорость предыдущего шага.
            next = GetWeights(state.shortNameHash, state.normalizedTime, forward, side, transition, useCustomJog, _clips,
                walkBlend > 0f && current.GroundPose == null);
        }
        if (current.Walk + next.Walk > 0f)
        {
            float entry = current.Walk > 0f ? current.Phase : next.Phase;
            float distance = _clips.IsMale ? MaleWalkDistance : VelvetDistance;
            float phase = AdvanceStride(ref _walkPhase, distance, (entry - WalkingLeftContact) * .5f, ground);
            if (walking) _lastWalkTime = Time.time;
            if (current.Walk > 0f) current = new Weights(0f, 0f, 0f, phase, current.Walk * walkBlend);
            if (next.Walk > 0f) next = new Weights(0f, 0f, 0f, phase, next.Walk * walkBlend);
        }
        else _walkPhase.Active = false;
        if (current.Jog + next.Jog > 0f)
        {
            float phase = AdvanceStride(ref _jogPhase, _jogStride, current.Jog > 0f ? current.Phase : next.Phase, ground);
            if (current.Jog > 0f) current = new Weights(current.Jog, 0f, 0f, phase);
            if (next.Jog > 0f) next = new Weights(next.Jog, 0f, 0f, phase);
        }
        else _jogPhase.Active = false;

        float? sneakPhase = null;
        if (current.Sneak + next.Sneak > 0f)
            sneakPhase = AdvanceStride(ref _sneakPhase, SneakStride, current.Sneak > 0f ? current.Phase : next.Phase, ground);
        else _sneakPhase.Active = false;
        if (_paws.Length != 0 && movement > 0f && forward > 2f)
            ApplyPaws(forward, side, movement, 0f);
        bool ownsTail = Apply(current, next, preserveUpperBody, sneakPhase);
        // У каждой стойки свой ритм. Смешиваем высоту шага, затем решаем ногу один раз.
        float block = outgoingBlock + incomingBlock;
        if (block > 0f)
        {
            for (int i = 0; i < _blockingLegs.Length; ++i)
            {
                float lift = outgoingBlock * BlockingLeg.Swing(from.shortNameHash, from.normalizedTime, forward, side, i == 0)
                    + incomingBlock * BlockingLeg.Swing(state.shortNameHash, state.normalizedTime, forward, side, i == 0);
                _blockingLegs[i].Apply(lift / block, block, GroundMask);
            }
        }
        return ownsTail;
    }

    internal static float WalkBlend(bool walking, bool active, float sinceWalk) =>
        walking ? 1f : active ? Mathf.SmoothStep(1f, 0f, sinceWalk / .15f) : 0f;

    private float AdvanceStride(ref StridePhase stride, float distance, float entryPhase, Transform? ground)
    {
        // Фаза аниматора задаёт ведущую ногу только при входе. Дальше измеряем путь относительно опоры.
        var root = _root.transform;
        Vector3 position = ground != null ? ground.InverseTransformPoint(root.position) : root.position;
        int frame = Time.frameCount;
        if (!stride.Active || frame - stride.Frame > 1)
            stride.Phase = Mathf.Repeat(entryPhase, 1f);
        else if (ReferenceEquals(ground, stride.Ground))
        {
            Vector3 delta = position - stride.Position;
            if (ground != null) delta = ground.TransformVector(delta);
            // Масштаб модели уже учтён в обратном преобразовании. Телепортация не является шагом.
            float advance = root.InverseTransformVector(delta).z;
            if (advance > 0f && advance < distance)
                stride.Phase = Mathf.Repeat(stride.Phase + advance / distance, 1f);
        }
        stride.Frame = frame;
        stride.Position = position;
        stride.Ground = ground;
        stride.Active = true;
        return stride.Phase;
    }

    private static float ForwardWeight(float forward, float side) =>
        forward > 0f ? forward / (forward + Mathf.Abs(side)) : 0f;

    private static float JogWeight(float forward, float side)
    {
        float jog = Mathf.InverseLerp(2f, 4f, forward) * (1f - Mathf.InverseLerp(4f, 7f, forward));
        return jog * ForwardWeight(forward, side);
    }

    internal static Weights GetWeights(int state, float phase, float forward, float side, float stateWeight, bool useCustomJog,
        Clips? clips = null, bool useWalk = false)
    {
        if (state == Movement && useWalk && forward > 0f && forward < 2f)
        {
            float along = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Abs(side) / forward);
            float walk = Mathf.InverseLerp(.15f, 1.05f, forward) * (1f - Mathf.InverseLerp(1.65f, 2f, forward));
            return new Weights(0f, 0f, 0f, phase, walk * along * stateWeight);
        }
        if (state == Movement && useCustomJog && (clips == null || clips.Jog != null))
            return new Weights(JogWeight(forward, side) * stateWeight, 0f, 0f, phase);
        if (state == Crouch)
        {
            // Смешиваем покой с шагом при начале движения, чтобы опорная нога сохраняла позу из клипа.
            float speed = new Vector2(forward, side).magnitude;
            float moving = Mathf.InverseLerp(.1f, .5f, speed);
            float forwardAlignment = forward / Mathf.Max(speed, .1f);
            float forwardStride = Mathf.InverseLerp(0f, .7071068f, forwardAlignment);
            return new Weights(0f, (1f - moving) * stateWeight, moving * forwardStride * stateWeight, phase);
        }
        // В sit down время состояния растёт даже при скорости -1.6. Клип лисы уже запечён в порядке показа.
        if ((state == SitDown || state == Seated) && clips?.SitDown != null)
            return new Weights(clips.SitDown, state == Seated ? 1f : phase, stateWeight);
        if (state == StandUp && clips?.StandUp != null)
            return new Weights(clips.StandUp, phase, stateWeight);
        return default;
    }

    internal bool Apply(Weights current, Weights next, bool preserveUpperBody, float? sneakPhase = null)
    {
        float authoredWeight = current.Total + next.Total;
        if (_clips.Jog == null) authoredWeight -= current.Jog + next.Jog;
        if (Walk == null) authoredWeight -= current.Walk + next.Walk;
        if (authoredWeight <= 0f)
        {
            _ownsSecondaryMotion = false;
            return false;
        }

        for (int i = 0; i < _bones.Length; i++)
            _baseRotations[i] = _blendedRotations[i] = _bones[i].localRotation;
        _baseHips = _blendedHips = _hips.localPosition;
        Array.Clear(_blendedWeights, 0, _blendedWeights.Length);
        _applied = true;

        // Эти клипы уже анимируют хвост и уши. Физика возобновится после выхода из них.
        if (!_ownsSecondaryMotion)
        {
            TailPhysics.Suspend(_root.GetInstanceID());
            _ownsSecondaryMotion = true;
        }
        float total = Mathf.Max(0f, 1f - authoredWeight);
        Blend(current, sneakPhase, ref total);
        Blend(next, sneakPhase, ref total);
        for (int i = 0; i < _bones.Length; i++)
            _bones[i].localRotation = preserveUpperBody && _upperBody[i] ? _baseRotations[i] : _blendedRotations[i];
        _hips.localPosition = _blendedHips;
        // При удержании оружия локти следуют игровой позе вместе с остальной частью рук.
        for (int i = 0; i < _correctives.Length; i++)
            _renderer.SetBlendShapeWeight(_correctives[i], preserveUpperBody && _upperBodyCorrectives[i] ? 0f : _blendedWeights[i]);
        return true;
    }

    private void Blend(Weights motion, float? sneakPhase, ref float total)
    {
        if (motion.GroundPose != null)
        {
            Blend(motion.GroundPose, motion.Phase, motion.GroundWeight, ref total);
            return;
        }
        float phase = Mathf.Repeat(motion.Phase, 1f);
        if (Walk != null) Blend(Walk, phase, motion.Walk, ref total);
        if (_clips.Jog != null) Blend(_clips.Jog, phase, motion.Jog, ref total);
        Blend(_clips.CrouchIdle, phase, motion.CrouchIdle, ref total);
        Blend(_clips.Sneak, sneakPhase ?? phase, motion.Sneak, ref total);
    }

    private void Blend(AnimationClip clip, float phase, float weight, ref float total)
    {
        if (weight <= 0f) return;
        // SampleAnimation оставляет каналы без кривых в позе предыдущего клипа.
        ClearCorrectives();
        clip.SampleAnimation(_root, phase * clip.length);
        total += weight;
        float fraction = weight / total;
        for (int i = 0; i < _bones.Length; i++)
            _blendedRotations[i] = Quaternion.Slerp(_blendedRotations[i], _bones[i].localRotation, fraction);
        _blendedHips = Vector3.Lerp(_blendedHips, _hips.localPosition, fraction);
        for (int i = 0; i < _correctives.Length; i++)
            _blendedWeights[i] += _renderer.GetBlendShapeWeight(_correctives[i]) * weight;
    }
}

[HarmonyPatch(typeof(Character), "UpdateWalking")]
internal static class VelvetWalkSpeed
{
    private const float Speed = 1.30f;

    internal static void Prefix(Character __instance, out float __state)
    {
        __state = 0f;
        if (__instance is not Player player || player != Player.m_localPlayer || !player.GetWalk() ||
            player.m_walkSpeed <= Speed || !BeastBodyPatch.IsBundleReadyFor(player) ||
            player.GetComponent<BeastBodyRig>().Locomotion?.VelvetEnabled != true) return;

        // Игра сама выбирает скорость приседания, бега и плавания и применяет эффекты к базовой скорости.
        __state = player.m_walkSpeed;
        player.m_walkSpeed = Speed;
    }

    internal static void Finalizer(Character __instance, float __state)
    {
        if (__state > Speed) __instance.m_walkSpeed = __state;
    }
}
