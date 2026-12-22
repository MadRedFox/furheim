using System;
using UnityEngine;

namespace ValheimFurryProject;

internal static class HelmetCheeks
{
    internal const string Full = "Helmet | Tuck cheek fur";
    internal const string Upper = "Bronze | Tuck upper fur";

    // Подготавливаем каналы один раз на модель. Вес принадлежит отдельному рендереру.
    internal static void Prepare(GameObject prefab, Mesh? fur)
    {
        string model = prefab.name;
        if (model is not ("fox2_F" or "fox2_M" or "wolf_F" or "wolf_M")) return;
        var body = prefab.GetComponentInChildren<SkinnedMeshRenderer>(true);
        var world = body.transform.localToWorldMatrix;
        var local = world.inverse;
        bool fox = model.StartsWith("fox2", StringComparison.Ordinal);
        float scale = model.EndsWith("_M", StringComparison.Ordinal) ? 1.2f : 1f;
        float eye = model switch { "fox2_F" => 1600, "fox2_M" => 1910, "wolf_F" => 1610, _ => 1935 };
        float limit = model switch { "fox2_F" => 30, "fox2_M" => 11, "wolf_F" => 46, _ => 48 };
        Add(body.sharedMesh);
        if (fur != null) Add(fur);

        void Add(Mesh mesh)
        {
            if (mesh.GetBlendShapeIndex(Full) >= 0) return;
            var points = mesh.vertices;
            var delta = new Vector3[points.Length];
            var upper = model == "fox2_M" ? null : new Vector3[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                // Координаты в миллиметрах с учётом осей импорта FBX.
                Vector3 p = world.MultiplyPoint3x4(points[i]) * 1000f;
                float height = (p.y - eye) / scale;
                if (height <= -110 || height >= limit) continue;
                float outside = Mathf.Abs(p.x) / scale - (fox ? 80 : 75);
                if (outside <= 0) continue;
                float depth = -p.z / scale;
                float mask = Ramp((height + 110) / 36) * Ramp((depth + 108) / 44)
                    * Ramp((92 - depth) / 49) * Ramp((limit - height) / 26);
                float amount = scale * mask * (.84f * outside - 10f * (float)Math.Tanh(outside / 17f));
                delta[i] = local.MultiplyVector(Vector3.left * (Mathf.Sign(p.x) * amount * .001f));
                if (upper != null) upper[i] = delta[i] * Ramp((height + 36) / 24);
            }
            mesh.AddBlendShapeFrame(Full, 100f, delta, null, null);
            if (upper != null) mesh.AddBlendShapeFrame(Upper, 100f, upper, null, null);
        }
    }

    private static float Ramp(float value)
    {
        float t = Mathf.Clamp01(value);
        return t * t * (3f - 2f * t);
    }
}
