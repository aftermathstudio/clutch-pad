namespace ClutchPad.Game;

/// <summary>Turns the game's internal names into the ones players use.</summary>
public static class Names
{
    private static readonly Dictionary<string, string> Weapons = new()
    {
        ["ak47"] = "AK-47", ["m4a1"] = "M4A4", ["m4a1_silencer"] = "M4A1-S", ["awp"] = "AWP", ["ssg08"] = "SSG 08",
        ["sg556"] = "SG 553", ["aug"] = "AUG", ["famas"] = "FAMAS", ["galilar"] = "Galil AR", ["g3sg1"] = "G3SG1",
        ["scar20"] = "SCAR-20", ["deagle"] = "Desert Eagle", ["revolver"] = "R8 Revolver", ["glock"] = "Glock-18",
        ["usp_silencer"] = "USP-S", ["hkp2000"] = "P2000", ["p250"] = "P250", ["fiveseven"] = "Five-SeveN",
        ["tec9"] = "Tec-9", ["cz75a"] = "CZ75-Auto", ["elite"] = "Dual Berettas", ["mac10"] = "MAC-10", ["mp9"] = "MP9",
        ["mp7"] = "MP7", ["mp5sd"] = "MP5-SD", ["ump45"] = "UMP-45", ["p90"] = "P90", ["bizon"] = "PP-Bizon",
        ["nova"] = "Nova", ["xm1014"] = "XM1014", ["mag7"] = "MAG-7", ["sawedoff"] = "Sawed-Off", ["m249"] = "M249",
        ["negev"] = "Negev", ["taser"] = "Zeus x27", ["c4"] = "C4", ["hegrenade"] = "HE grenade",
        ["flashbang"] = "Flashbang", ["smokegrenade"] = "Smoke grenade", ["molotov"] = "Molotov",
        ["incgrenade"] = "Incendiary grenade", ["decoy"] = "Decoy grenade",
    };

    /// <summary>"workshop/123/de_secret" becomes "de_secret".</summary>
    public static string MapId(string? raw) => (raw ?? "").Split('/')[^1].ToLowerInvariant();

    /// <summary>"de_dust2" becomes "Dust II".</summary>
    public static string Map(string? raw)
    {
        string id = MapId(raw);
        int cut = id.IndexOf('_');
        if (cut is > 0 and < 5)
        {
            id = id[(cut + 1)..];
        }

        return id switch
        {
            "" => "",
            "dust2" => "Dust II",
            "cbble" => "Cobblestone",
            _ => char.ToUpperInvariant(id[0]) + id[1..].Replace('_', ' '),
        };
    }

    public static string Mode(string? raw) => raw switch
    {
        null or "" => "",
        "scrimcomp2v2" => "Wingman",
        "gungameprogressive" => "Arms Race",
        "gungametrbomb" => "Demolition",
        _ => char.ToUpperInvariant(raw[0]) + raw[1..].Replace('_', ' '),
    };

    public static string WeaponId(string raw) => raw.StartsWith("weapon_", StringComparison.Ordinal) ? raw[7..] : raw;

    public static string Weapon(string id, string type)
    {
        if (Weapons.TryGetValue(id, out string? name))
        {
            return name;
        }

        return type == "Knife" || id.Contains("knife") || id == "bayonet" ? "Knife" : id.ToUpperInvariant();
    }
}
