using System.Globalization;
using SubmarineTracker.Resources;

namespace SubmarineTracker.Data;

public enum NameOptions
{
    Default = 0,
    FullName = 1,
    OnlyTag = 2,
    OnlyName = 3,
    Initials = 4,
    OnlyInitials = 5,
    Anon = 6,
}

public class NameConverter
{
    public string GetName(FreeCompany fc)
    {
        return GenerateName(fc);
    }

    public string GetSub(Submarine sub, FreeCompany fc, bool includeSubName = true)
    {
        var name = includeSubName ? $"{sub.Name} ({GenerateName(fc)})" : GenerateName(fc);
        return Plugin.Configuration.NameOption != NameOptions.Anon ? name : $"{Utils.GenerateHashedName(name)}@{fc.World}";
    }

    public string GetJustSub(Submarine sub)
    {
        return Plugin.Configuration.NameOption != NameOptions.Anon ? sub.Name : Utils.GenerateHashedName(sub.Name);
    }

    public string GetSubIdentifier(Submarine sub, FreeCompany fc)
    {
        var name = $"[{GenerateName(fc)}] {sub.Name} ({sub.Identifier()})";
        return Plugin.Configuration.NameOption != NameOptions.Anon ? name : $"{Utils.GenerateHashedName(name)}@{fc.World}";
    }

    public string GetCombinedName(FreeCompany fc)
    {
        var name = $"({fc.Tag}) {fc.CharacterName}@{fc.World}";
        return Plugin.Configuration.NameOption != NameOptions.Anon ? name : $"{Utils.GenerateHashedName(name)}@{fc.World}";
    }

    public string GetCharacterName(string name)
    {
        return Plugin.Configuration.NameOption == NameOptions.Anon ? Utils.GenerateHashedName(name) : name;
    }

    private string GenerateName(FreeCompany fc)
    {
        return Plugin.Configuration.NameOption switch
        {
            NameOptions.Default => $"{fc.Tag}@{fc.World}",
            NameOptions.FullName => $"{fc.CharacterName}@{fc.World}",
            NameOptions.OnlyTag => $"{fc.Tag}",
            NameOptions.OnlyName => $"{fc.CharacterName}",
            NameOptions.Initials => $"{ToInitials(fc.CharacterName)}@{fc.World}",
            NameOptions.OnlyInitials => ToInitials(fc.CharacterName),
            NameOptions.Anon => Utils.GenerateHashedName($"{fc.CharacterName}{fc.Tag}@{fc.World}"),
            _ => Language.TermUnknown
        };
    }

    // 台服角色名只有一段（不可含空格）：不足兩段時取第一個文字元素。每幀路徑上，不能擲。
    private static string ToInitials(string characterName)
    {
        var parts = characterName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
            return $"{parts[0][0]}. {parts[1][0]}.";

        return parts.Length == 1 ? $"{StringInfo.GetNextTextElement(parts[0])}." : "?";
    }
}

public static class NameUtil
{
    public static string GetName(this NameOptions n)
    {
        return n switch
        {
            NameOptions.Default => Language.NameOptionDefault,
            NameOptions.FullName => Language.NameOptionFullName,
            NameOptions.OnlyTag => Language.NameOptionTag,
            NameOptions.OnlyName => Language.NameOptionName,
            NameOptions.Initials => Language.NameOptionInitials,
            NameOptions.OnlyInitials => Language.NameOptionOnlyInitials,
            NameOptions.Anon => Language.NameOptionAnon,
            _ => Language.TermUnknown
        };
    }

    public static string GetExample(this NameOptions n)
    {
        return n switch
        {
            NameOptions.Default => "XYZ@Balmung",
            NameOptions.FullName => "Limsa Miqo@Balmung",
            NameOptions.OnlyTag => "CAT",
            NameOptions.OnlyName => "Rain Fhuz",
            NameOptions.Initials => "E. R.@Phoenix",
            NameOptions.OnlyInitials => "R. P.",
            NameOptions.Anon => "FE44BFE5AE",
            _ => Language.TermUnknown
        };
    }
}
