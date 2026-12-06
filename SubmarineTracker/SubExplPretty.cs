using Lumina.Excel.Sheets;

namespace SubmarineTracker;

public static class SubmarineExplorationExtensions
{
    private const char IdeographicSpace = (char) 0x3000;

    public static string ToName(this SubmarineExploration sheet) =>
        Utils.UpperCaseStr(sheet.Destination);

    /// <summary>
    /// 碼會自己在前面加字母時用的航點名：台服 Destination 自帶「Location＋全形空格」前綴（例：「A　潔白淺灘」），這裡剝掉；
    /// 判斷只看同一列的 Location，不寫死字母表；沒有前綴（國際服格式）原樣。
    /// </summary>
    public static string DisplayName(this SubmarineExploration sheet)
    {
        var destination = sheet.Destination.ExtractText();
        var location = sheet.Location.ExtractText();
        if (location.Length != 0 && destination.Length > location.Length + 1 &&
            destination.StartsWith(location, StringComparison.Ordinal) && destination[location.Length] == IdeographicSpace)
            destination = destination[(location.Length + 1)..];

        return Utils.UpperCaseStr(destination);
    }

    /// <summary>這一列在目前遊戲資料裡是真的航點（有名字、屬於某張地圖）；國際服較新的航點在台服是空列。</summary>
    public static bool ExistsInGame(this SubmarineExploration sheet) =>
        !sheet.Destination.IsEmpty && sheet.Map.RowId != 0;

    public static uint GetDistance(this SubmarineExploration sheet, SubmarineExploration otherSheet) =>
        (uint)Math.Floor(Vector3.Distance(new Vector3(sheet.X, sheet.Y, sheet.Z), new Vector3(otherSheet.X, otherSheet.Y, otherSheet.Z)) * 0.035);

    public static uint CalcTime(this SubmarineExploration sheet, SubmarineExploration otherSheet, float speed) =>
        GetVoyageTime(sheet, otherSheet, speed) + otherSheet.GetSurveyTime(speed);

    private static uint GetSurveyTime(this SubmarineExploration sheet, float speed)
    {
        if (speed < 1)
            speed = 1;

        return (uint) Math.Floor(sheet.SurveyDurationmin * 7000 / (speed * 100) * 60);
    }

    private static uint GetVoyageTime(this SubmarineExploration sheet, SubmarineExploration otherSheet, float speed)
    {
        if (speed < 1)
            speed = 1;

        return (uint) Math.Floor(Vector3.Distance(new Vector3(sheet.X, sheet.Y, sheet.Z), new Vector3(otherSheet.X, otherSheet.Y, otherSheet.Z)) * 3990 / (speed * 100) * 60);
    }
}
