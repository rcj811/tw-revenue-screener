namespace TwScreener.App;

/// <summary>全程式共用的字體設定（可在主畫面調整）</summary>
public static class UiFont
{
    public const string Family = "Microsoft JhengHei UI";
    public static float Size { get; set; } = 9.5f;
    /// <summary>以 9.5pt 為基準的縮放比例，給圖表內的小字用</summary>
    public static float Scale => Size / 9.5f;
}
