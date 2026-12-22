namespace ValheimFurryProject;

internal static class VisItem
{
    internal static string Name(int hash)
    {
        var db = ObjectDB.instance;
        if (hash == 0 || db == null) return "";
        var prefab = db.GetItemPrefab(hash);
        return prefab != null ? prefab.name : "";
    }
}
