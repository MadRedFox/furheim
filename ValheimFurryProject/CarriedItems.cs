using UnityEngine;

namespace ValheimFurryProject;

using ItemType = ItemDrop.ItemData.ItemType;

internal sealed class CarriedItems
{
    private readonly Slot _right = new(), _left = new(), _rightBack = new(), _leftBack = new();

    internal void Sync(BeastBodyRig rig, VisEquipment equipment)
    {
        bool female = rig.ArmorModelIndex == 1;
        _right.Sync(rig, equipment.m_rightItemInstance, equipment.m_currentRightItemHash,
            equipment.m_rightHand, equipment.m_leftHand, female);
        _left.Sync(rig, equipment.m_leftItemInstance, equipment.m_currentLeftItemHash,
            equipment.m_leftHand, equipment.m_rightHand, female);
        _rightBack.SyncBack(rig, equipment, equipment.m_rightBackItemInstance, equipment.m_currentRightBackItemHash, female);
        _leftBack.SyncBack(rig, equipment, equipment.m_leftBackItemInstance, equipment.m_currentLeftBackItemHash, female);
    }

    internal void Clear()
    {
        _right.Clear();
        _left.Clear();
        _rightBack.Clear();
        _leftBack.Clear();
    }

    private sealed class Slot
    {
        private static readonly Quaternion StowedBow = Quaternion.Euler(10f, 0f, 80f);
        private static readonly Quaternion GreatswordClearance = Quaternion.Euler(-8f, 0f, 0f) * Quaternion.Euler(0f, 4f, 0f);
        private GameObject? _instance;
        private Transform? _joint;
        private Transform? _target, _otherHand;
        private Vector3 _position, _scale;
        private Quaternion _rotation, _restCorrection;
        private ItemType _type;
        private Skills.SkillType _skill;
        private int _hash;

        internal void Clear()
        {
            if (_instance != null && _joint != null && _instance.transform.parent == _joint)
            {
                var item = _instance.transform;
                item.localPosition = _position;
                item.localRotation = _rotation;
                item.localScale = _scale;
            }
            _instance = null;
            _joint = _target = _otherHand = null;
        }

        internal void SyncBack(BeastBodyRig rig, VisEquipment equipment, GameObject? instance, int hash, bool female)
        {
            if (instance == null)
            {
                if (!ReferenceEquals(_instance, null)) Clear();
                return;
            }
            var joint = instance.transform.parent;
            if (joint != equipment.m_backMelee && joint != equipment.m_backTwohandedMelee &&
                joint != equipment.m_backAtgeir && joint != equipment.m_backShield &&
                joint != equipment.m_backBow && joint != equipment.m_backTool)
                joint = null;
            Sync(rig, instance, hash, joint, null, female, equipment);
        }

        internal void Sync(BeastBodyRig rig, GameObject? instance, int hash, Transform? joint,
            Transform? other, bool female, VisEquipment? back = null)
        {
            // У attach_skin нет жёсткой привязки к точке хвата.
            if (instance == null || joint == null || instance.transform.parent != joint)
            {
                if (!ReferenceEquals(_instance, null)) Clear();
                return;
            }

            var item = instance.transform;
            if (_instance != instance || _joint != joint || _hash != hash)
            {
                Clear();
                if (joint.parent == null || rig.BonePairs == null) return;
                foreach (var pair in rig.BonePairs)
                {
                    if (pair.Game != joint.parent || pair.Bundle == null) continue;
                    _target = pair.Bundle;
                    // У таза оси двух скелетов отличаются на четверть оборота.
                    _restCorrection = Quaternion.Inverse(pair.GameRestWorldInv * pair.BundleRestWorld);
                    break;
                }
                if (_target == null) return;
                _instance = instance;
                _joint = joint;
                _hash = hash;
                _position = item.localPosition;
                _rotation = item.localRotation;
                _scale = item.localScale;
                _type = ItemType.None;
                _skill = default;
                if (ObjectDB.instance != null && ObjectDB.instance.GetItemPrefab(hash) is { } prefab &&
                    prefab.TryGetComponent<ItemDrop>(out var drop))
                {
                    _type = drop.m_itemData.m_shared.m_itemType;
                    _skill = drop.m_itemData.m_shared.m_skillType;
                }
                if (other != null && rig.Host != null &&
                    _type is ItemType.TwoHandedWeapon or ItemType.TwoHandedWeaponLeft)
                    _otherHand = BeastBodyPatch.TryGetBundleBone(rig.Host, other.parent);
            }

            if (_target == null)
            {
                Clear();
                return;
            }
            // Кисть уже учитывает рост. Масштабируем предмет и его equipoffset вокруг точки хвата.
            float size = rig.Proportions.EquipmentScale * (!female ? 1f : _type == ItemType.Shield ? .85f : .9f);
            Vector3 origin;
            var frame = _target.rotation * _restCorrection;
            var orientation = frame * joint.localRotation;
            if (back == null)
            {
                origin = Grip(_target, joint, female);
                if (_otherHand != null && other != null)
                    orientation = AlignHandle(joint, other, Grip(_otherHand, other, female) - origin, orientation,
                        female && _skill == Skills.SkillType.Swords);
                else if (_type == ItemType.OneHandedWeapon && _skill == Skills.SkillType.Axes)
                    orientation *= Quaternion.Euler(0f, female ? 4f : 2f, 0f);
            }
            else
            {
                var offset = Quaternion.Inverse(joint.parent.rotation) * (joint.position - joint.parent.position);
                if (female) offset *= .85f;
                if (joint == back.m_backTool)
                {
                    offset.x *= 1.23f;
                    if (female) offset.z -= .1f * offset.x;
                }
                if (joint == back.m_backBow)
                {
                    // Разворачиваем лук вдоль спины, чтобы тетива не пересекала корпус.
                    offset.z *= 1.32f;
                    if (rig.ArmorSpecies == "deer") offset.x *= 2f;
                    if (rig.ArmorSpecies == "dragon" && !female) offset.x *= 1.5f;
                    orientation *= StowedBow;
                }
                if (joint == back.m_backMelee && _skill == Skills.SkillType.Axes)
                {
                    // Отводим лезвие от основания хвоста, оставляя рукоять у плеча.
                    if (rig.ArmorSpecies == "deer") orientation *= Quaternion.Euler(0f, -12f, 0f);
                    if (rig.ArmorSpecies == "dragon" && female) orientation *= Quaternion.Euler(0f, -4f, 0f);
                }
                origin = _target.position + frame * (offset * rig.Proportions.EquipmentScale);
            }

            // Каждый кадр начинаем с исходного equipoffset, в том числе после смены облика.
            item.SetPositionAndRotation(origin + orientation * Vector3.Scale(joint.lossyScale, _position * size),
                orientation * _rotation);
            item.localScale = _scale * size;
        }

        private static Quaternion AlignHandle(Transform joint, Transform other, Vector3 span, Quaternion orientation,
            bool clearShoulder)
        {
            // Ось рукояти совпадает с Z точки хвата. У кирки на плече вторая рука свободна.
            var source = Quaternion.Inverse(joint.rotation) * (other.position - joint.position);
            float radial = new Vector2(source.x, source.y).magnitude;
            float weight = Mathf.InverseLerp(.12f, .04f, radial) * Mathf.InverseLerp(.04f, .1f, Mathf.Abs(source.z));
            if (weight <= 0 || span.sqrMagnitude < .0025f) return orientation;
            var axis = orientation * (source.z > 0 ? Vector3.forward : Vector3.back);
            var correction = Quaternion.FromToRotation(axis, span);
            var limited = Quaternion.RotateTowards(Quaternion.identity, correction, 15f);
            var aligned = limited * orientation;
            if (clearShoulder) aligned *= GreatswordClearance;
            return Quaternion.Slerp(orientation, aligned, weight);
        }

        // От запястья до средней костяшки около 115 мм у женской модели и 136 мм у мужской.
        private static Vector3 Grip(Transform palm, Transform joint, bool female) =>
            palm.TransformPoint(joint.localPosition * (female ? 1f : 1.14f));
    }
}
