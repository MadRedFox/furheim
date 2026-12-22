using System.Globalization;
using UnityEngine;
using ValheimFurryProject;

internal static class HairPositionChecks
{
    internal static void Run(Action<bool, string> check)
    {
        string key = HairPositionData.Key("fox", 0, "Hair2");
        string female = HairPositionData.Key("fox", 1, "Hair2");
        string otherHair = HairPositionData.Key("fox", 0, "Hair3");
        string polar = HairPositionData.Key("fox_polar", 0, "Hair2");
        string cat = HairPositionData.Key("cat1", 0, "Hair2");
        var baseline = new HairPosition(2, -5, .25f);
        var adjusted = new HairPosition(4.5f, -7, 3);
        var draft = new HairPositionDraft();
        check(key == "ArcticFox.Furheim.Hair/fox/0/Hair2", "Unexpected hair save namespace.");
        check(HairPositionData.Key("a/b", 0, "c") != HairPositionData.Key("a", 0, "b/c"),
            "Hair key components collided.");
        check(draft.Get(key, baseline).Equals(baseline), "New hair did not start at its defaults.");
        draft.Set(key, adjusted);
        check(draft.Get(female, baseline).Equals(baseline), "Hair changes leaked to another body type.");
        check(draft.Get(otherHair, baseline).Equals(baseline), "Hair changes leaked to another hairstyle.");
        check(draft.Get(polar, baseline).Equals(baseline), "Red fox settings leaked to polar fox.");
        check(draft.Get(key, baseline).Equals(adjusted), "Returning to a hairstyle lost its draft.");
        draft.Set(female, baseline);
        draft.Set(polar, adjusted);
        check(draft.Get(cat, baseline).Equals(baseline), "Cat 1 inherited a fox hair adjustment.");
        var catPosition = new HairPosition(-1, 2, 3);
        draft.Set(cat, catPosition);

        var data = new Dictionary<string, string> { ["OtherMod.Data"] = "untouched", [key] = "future-format" };
        var before = data.OrderBy(p => p.Key).ToArray();
        Dictionary<string, string> serialized;
        using (new SpeciesSelection.PreviewSave(data, "fox") { Hair = draft.Inject(data, "fox") })
        {
            check(HairPositionData.Read(data, key, baseline).Equals(adjusted), "Creation lost the adjusted position.");
            check(data.ContainsKey(female), "Creation lost the other body type's draft.");
            check(!data.ContainsKey(polar) && !data.ContainsKey(cat), "Creation included an appearance only browsed.");
            serialized = new Dictionary<string, string>(data);
        }
        check(before.SequenceEqual(data.OrderBy(p => p.Key)), "Save cleanup did not restore exact preview data.");
        using (new SpeciesSelection.PreviewSave(data, "cat1") { Hair = draft.Inject(data, "cat1") })
        {
            check(data[RaceIdentity.Key] == "cat1" && HairPositionData.Read(data, cat, baseline).Equals(catPosition) &&
                data[key] == "future-format" && !data.ContainsKey(polar) && !data.ContainsKey(female),
                "Cat 1 hair save modified fox settings or lost its own adjustment.");
        }
        check(before.SequenceEqual(data.OrderBy(p => p.Key)), "Cat 1 leaked temporary hair or species data.");
        check(serialized["OtherMod.Data"] == "untouched", "Hair save touched unrelated data.");
        check(HairPositionData.Read(serialized, key, default).Equals(adjusted), "Reload lost hair positioning.");
        check(HairPositionData.Read(new Dictionary<string, string>(), key, baseline).Equals(baseline),
            "Second character inherited the first's hair position.");
        try
        {
            using var save = new SpeciesSelection.PreviewSave(data, "fox") { Hair = draft.Inject(data, "fox") };
            throw new IOException("Simulated serialization failure.");
        }
        catch (IOException)
        {
            check(before.SequenceEqual(data.OrderBy(p => p.Key)), "Failed save leaked preview data.");
        }
        using (draft.Inject(data, "fox"))
            check(HairPositionData.Read(data, key, baseline).Equals(adjusted), "Retry lost the draft after a failed save.");
        using (draft.Inject(data, RaceIdentity.Human))
            check(before.SequenceEqual(data.OrderBy(p => p.Key)), "Human creation saved fox adjustments.");
        draft.Clear();
        check(draft.Get(key, baseline).Equals(baseline), "Cancel did not discard the draft.");

        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
            HairPositionData.Write(serialized, key, adjusted);
            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            check(HairPositionData.Read(serialized, key, default).Equals(adjusted), "Language change corrupted hair data.");
        }
        finally { CultureInfo.CurrentCulture = culture; }
        foreach (string invalid in new[] { "", "1|NaN|0|0", "1|Infinity|0|0", "1|10001|0|0", "2|1|2|3", "1|1|2", "1|1|2|3|4" })
        {
            serialized[key] = invalid;
            check(HairPositionData.Read(serialized, key, baseline).Equals(baseline), "Applied invalid hair data " + invalid);
            check(serialized[key] == invalid, "Reading unknown hair data overwrote it.");
        }
        HairPositionData.Write(serialized, key, default);
        check(HairPositionData.Read(serialized, key, baseline).Equals(default(HairPosition)),
            "Explicit zero did not override nonzero defaults.");
        bool rejected = false;
        try { draft.Set(key, new HairPosition(float.NaN, 0, 0)); }
        catch (ArgumentOutOfRangeException) { rejected = true; }
        check(rejected, "Non-finite slider input accepted.");
        CheckReplication(check);
    }

    private static void CheckReplication(Action<bool, string> check)
    {
        var owner = new Player();
        var remote = new Player();
        remote.View.Owner = false;
        var hair = new Vector3(.0002f, -.0005f, .0001f);
        var helmet = new Vector3(.001f, .002f, -.001f);
        var beard = new Vector3(.0004f, 0, 0);
        OffsetSync.Push(owner, hair, helmet, beard);
        check(owner.View.Data.Vectors.Count == 3, "Missing distinct hair, helmet and beard keys.");
        foreach (var pair in owner.View.Data.Vectors) remote.View.Data.Vectors[pair.Key] = pair.Value;
        OffsetSync.Push(remote, default, default, default);
        check(OffsetSync.ReadHair(remote) == hair, "Remote hair differs from the owner.");
        check(OffsetSync.ReadHelm(remote) == helmet, "Helmet replication changed.");
        check(OffsetSync.ReadBeard(remote) == beard, "Beard offset must be independent of hair.");
        check(remote.View.Data.Writes == 0, "Non-owner wrote to the remote ZDO.");
        var preview = new Player { m_nview = null };
        OffsetSync.Push(preview, hair, helmet, beard);
        check(preview.View.Data.Writes == 0 && OffsetSync.ReadHair(preview) == Vector3.zero,
            "ZDO-less preview accessed network state.");
        var invalid = new Player();
        invalid.View.Valid = false;
        OffsetSync.Push(invalid, hair, helmet, beard);
        check(invalid.View.Data.Writes == 0, "Invalid view accepted offsets.");
    }
}
