using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ValheimFurryProject
{
    internal sealed class BlockingLeg
    {
        private readonly Transform _root, _hip, _knee, _hock, _toe;
        private readonly float _thigh, _shin, _foot;
        private readonly Quaternion _restHock, _restToe;
        private readonly Vector3 _restFoot;
        private readonly Pad[] _sole;
        private readonly Vector3 _crossSlope, _alongSlope;
        private Quaternion _hipInput, _kneeInput, _hockInput, _toeInput;
        private bool _changed;

        // Относительно основания пальцев обе кости имеют общий центр вращения.
        private readonly struct Pad
        {
            internal readonly Vector3 Foot, Toe;
            internal Pad(Vector3 offset, float weight)
            {
                Foot = offset * (1f - weight);
                Toe = offset * weight;
            }
        }

        private static float Weight(BoneWeight w, int index) =>
            w.boneIndex0 == index ? w.weight0 : w.boneIndex1 == index ? w.weight1 :
            w.boneIndex2 == index ? w.weight2 : w.boneIndex3 == index ? w.weight3 : 0f;

        internal BlockingLeg(Transform root, Transform toe, SkinnedMeshRenderer body)
        {
            _root = root;
            _toe = toe;
            _hock = toe.parent;
            _knee = _hock.parent;
            _hip = _knee.parent;
            Vector3 pivot = Local(_toe);
            _restFoot = pivot - Local(_hock);
            _foot = _restFoot.magnitude;
            _shin = Vector3.Distance(Local(_knee), Local(_hock));
            _thigh = Vector3.Distance(Local(_hip), Local(_knee));
            _restHock = Quaternion.Inverse(root.rotation) * _hock.rotation;
            _restToe = Quaternion.Inverse(root.rotation) * _toe.rotation;

            var mesh = body.sharedMesh;
            var bones = body.bones;
            int toeId = Array.IndexOf(bones, _toe), footId = Array.IndexOf(bones, _hock);
            if (toeId < 0 || footId < 0 || !mesh.isReadable)
                throw new InvalidDataException($"Cannot measure {toe.name} on {mesh.name}.");
            var points = mesh.vertices;
            var weights = mesh.boneWeights;
            var rest = root.worldToLocalMatrix * body.transform.localToWorldMatrix;
            var sole = new List<Pad>();
            var flat = new List<Pad>();
            for (int i = 0; i < points.Length; ++i)
            {
                float w = Weight(weights[i], toeId);
                if (w + Weight(weights[i], footId) < .999f) continue;
                Vector3 p = rest.MultiplyPoint3x4(points[i]);
                if (p.y > .085f) continue;
                var pad = new Pad(p - pivot, w);
                sole.Add(pad);
                if (p.y <= .0002f) flat.Add(pad);
            }
            if (flat.Count < 3) throw new InvalidDataException($"Missing sole on {mesh.name}/{toe.name}.");
            _sole = sole.ToArray();
            (_crossSlope, _alongSlope) = FitSole(flat);
        }

        // Подошва частично следует за плюсной, особенно у копыт. Оцениваем обе поправки
        // наклона один раз по вершинам, которые в позе покоя лежат на плоскости опоры.
        private static (Vector3, Vector3) FitSole(List<Pad> flat)
        {
            Vector3 center = Vector3.zero;
            foreach (var p in flat) center += p.Toe;
            center /= flat.Count;
            float xx = 0f, xz = 0f, zz = 0f;
            Vector3 x = Vector3.zero, z = Vector3.zero;
            foreach (var p in flat)
            {
                Vector3 d = p.Toe - center;
                xx += d.x * d.x;
                xz += d.x * d.z;
                zz += d.z * d.z;
                x += d.x * p.Foot;
                z += d.z * p.Foot;
            }
            float det = xx * zz - xz * xz;
            if (det < 1e-12f) throw new InvalidDataException("Degenerate support polygon.");
            return ((xz * z - zz * x) / det, (xz * x - xx * z) / det);
        }

        private Vector3 Local(Transform t) => _root.InverseTransformPoint(t.position);

        internal void Restore()
        {
            if (!_changed) return;
            _hip.localRotation = _hipInput;
            _knee.localRotation = _kneeInput;
            _hock.localRotation = _hockInput;
            _toe.localRotation = _toeInput;
            _changed = false;
        }

        private static readonly int Shield = Animator.StringToHash("Shield blocking");
        private static readonly int OneHand = Animator.StringToHash("One handed Blocking");
        private static readonly int BothHands = Animator.StringToHash("Two handed blocking");
        private static readonly int BothHandsAlt = Animator.StringToHash("Two handed blocking 0");
        private static readonly int Greatsword = Animator.StringToHash("Greatsword blocking");

        // Центр переноса измерен по горизонтальному ходу лапы в исходных деревьях.
        internal static float Swing(int state, float phase, float forward, float side, bool left)
        {
            float speed = new Vector2(forward, side).magnitude;
            if (speed <= .1f) return 0f;
            float total = Mathf.Abs(forward) + Mathf.Abs(side);
            float center = .03f;
            if (state == Shield)
            {
                float fast = Mathf.InverseLerp(1f, 4f, speed);
                center = .02f + Mathf.Min(0f, forward) / total * (.025f + .035f * fast);
            }
            else
            {
                center += .085f * Mathf.Min(0f, forward) / total;
                if (state == OneHand || state == BothHands || state == BothHandsAlt || state == Greatsword)
                    center += (side < 0f ? .11f : .025f) * side / total;
            }
            float offset = Mathf.Repeat(phase - center + (left ? .5f : 0f), 1f) - .5f;
            float width = .215f + .027f * Mathf.InverseLerp(1f, 4f, speed);
            float t = Mathf.Clamp01(Mathf.Abs(offset) / width);
            return .5f * (1f + Mathf.Cos(Mathf.PI * t)) * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.1f, 1f, speed));
        }

        internal void Apply(float swing, float blend, int groundMask)
        {
            _hipInput = _hip.localRotation;
            _kneeInput = _knee.localRotation;
            _hockInput = _hock.localRotation;
            _toeInput = _toe.localRotation;
            _changed = true;
            Vector3 hip = Local(_hip), knee = Local(_knee), hock = Local(_hock), toe = Local(_toe);
            Vector3 plane = Vector3.ProjectOnPlane(toe, Vector3.up);
            Vector3 normal = Vector3.up;
            Vector3 ray = _root.TransformPoint(plane + Vector3.up * .28f);
            if (Physics.Raycast(ray, -_root.up, out var hit, .56f * _root.lossyScale.y, groundMask,
                    QueryTriggerInteraction.Ignore) && Vector3.Dot(hit.normal, _root.up) > .65f)
            {
                plane = _root.InverseTransformPoint(hit.point);
                normal = _root.InverseTransformDirection(hit.normal);
            }
            var inv = Quaternion.Inverse(_root.rotation);
            Quaternion toeDelta = inv * _toe.rotation * Quaternion.Inverse(_restToe);
            // При быстром приставном шаге носок проходит через вертикаль.
            // Выделяем поворот вокруг оси опоры без проекции носка, которая там меняет знак.
            var yaw = new Quaternion(0f, toeDelta.y, 0f, toeDelta.w).normalized;
            Vector3 forward = yaw * Vector3.forward;
            Vector3 bend = Vector3.Cross(knee - hip, hock - knee).normalized;
            Vector3 pole = Vector3.Cross(hock - hip, bend).normalized + .25f * forward;
            float lift = .22f * _foot * swing;
            Vector3 pivot = plane + Vector3.up * (lift + _foot * (.018f + .32f * swing));
            Quaternion footRot = Quaternion.identity, toeRot = Quaternion.identity;
            Vector3 joint = hock, middle = knee;
            // Высота самой нижней точки зависит от итогового поворота плюсны.
            for (int pass = 0; pass < 4; ++pass)
            {
                pivot = Reach(hip, new Vector3(plane.x, pivot.y, plane.z));
                Solve(hip, pivot, pole, out middle, out joint);
                footRot = Quaternion.FromToRotation(yaw * _restFoot, pivot - joint) * yaw;
                Vector3 f = Quaternion.Inverse(footRot) * normal;
                var level = new Vector3(Vector3.Dot(_crossSlope, f - Vector3.up), 1f,
                    Vector3.Dot(_alongSlope, f - Vector3.up));
                toeRot = Quaternion.FromToRotation(yaw * level, normal) * yaw;
                var roll = Quaternion.FromToRotation(toeRot * (_restToe * Vector3.up), pivot - joint);
                toeRot = Quaternion.Slerp(Quaternion.identity, roll, .54f * swing) * toeRot;
                if (pass == 3) break;
                Vector3 t = Quaternion.Inverse(toeRot) * normal;
                float low = float.PositiveInfinity;
                foreach (var p in _sole)
                    low = Mathf.Min(low, Vector3.Dot(f, p.Foot) + Vector3.Dot(t, p.Toe));
                pivot.y += (lift - low - Vector3.Dot(pivot - plane, normal)) / normal.y;
            }

            Quaternion rootRot = _root.rotation;
            var thighRot = Quaternion.FromToRotation(knee - hip, middle - hip) * (inv * _hip.rotation);
            var shinRot = Quaternion.FromToRotation(hock - knee, joint - middle) * (inv * _knee.rotation);
            _hip.rotation = rootRot * thighRot;
            _knee.rotation = rootRot * shinRot;
            _hock.rotation = rootRot * footRot * _restHock;
            _toe.rotation = rootRot * toeRot * _restToe;
            if (blend >= 1f) return;
            _hip.localRotation = Quaternion.Slerp(_hipInput, _hip.localRotation, blend);
            _knee.localRotation = Quaternion.Slerp(_kneeInput, _knee.localRotation, blend);
            _hock.localRotation = Quaternion.Slerp(_hockInput, _hock.localRotation, blend);
            _toe.localRotation = Quaternion.Slerp(_toeInput, _toe.localRotation, blend);
        }

        private Vector3 Reach(Vector3 hip, Vector3 pivot)
        {
            // За границей досягаемости мягко укорачиваем шаг, не растягивая кости.
            float reach = .985f * (_thigh + _shin + _foot);
            pivot.y = Mathf.Max(pivot.y, hip.y - reach);
            var offset = pivot - hip;
            float along = Mathf.Sqrt(Mathf.Max(0, reach * reach - offset.y * offset.y));
            offset.y = 0f;
            float distance = offset.magnitude;
            float margin = Mathf.Min(.075f, along * .5f);
            float excess = distance - along + margin;
            if (excess <= 0f) return pivot;
            float limit = along - margin * margin / (margin + excess);
            pivot += offset * (limit / distance - 1f);
            return pivot;
        }

        private void Solve(Vector3 hip, Vector3 pivot, Vector3 pole, out Vector3 knee, out Vector3 hock)
        {
            Vector3 axis = pivot - hip;
            float d = axis.magnitude;
            axis /= d;
            var front = Vector3.ProjectOnPlane(pole, axis).normalized;
            float length = _thigh + _shin;
            float angle = Mathf.Acos(Mathf.Clamp((d*d + _foot*_foot - length*length) / (2f*d*_foot), -1f, 1f));
            float bend = Mathf.Min(.7f, .62f * angle);
            // В широкой стойке не укладываем плюсну на пол. В плоскости ноги
            // плавно ограничиваем её наклон и передаём оставшееся сгибание колену.
            float vertical = Mathf.Sqrt(axis.y * axis.y + front.y * front.y);
            float limit = Mathf.Acos(.75f / Mathf.Max(.75f, vertical)) - Mathf.Atan2(front.y, -axis.y);
            limit = Mathf.Max(.10f, limit);
            float overlap = Mathf.Max(0f, .2f - Mathf.Abs(bend - limit));
            bend = Mathf.Min(bend, limit) - overlap * overlap / .8f;
            hock = pivot - _foot * (axis * Mathf.Cos(bend) + front * Mathf.Sin(bend));
            Vector3 upper = hock - hip;
            float span = upper.magnitude;
            float projection = (_thigh*_thigh + span*span - _shin*_shin) / (2f * span);
            float height = Mathf.Sqrt(Mathf.Max(0f, _thigh*_thigh - projection*projection));
            Vector3 normal = Vector3.Cross(axis, front);
            knee = hip + upper * (projection / span) + Vector3.Cross(normal, upper) * (height / span);
        }
    }
}
