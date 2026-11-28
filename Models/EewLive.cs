namespace NekoNoTe.Models;

/// <summary>緊急地震速報で、地域ごとに予想されている震度</summary>
public sealed record EewLiveArea(string Name, int Scale, string ScaleLabel, bool IsWarning);

/// <summary>
/// 緊急地震速報の «今の内容»。続報が来るたびに新しいものに置き換わる(オーバーレイのライブ表示用)。
/// 通知(AlertInfo)は 1 つの地震につき最初の 1 回だけだが、こちらは全部の報を運ぶ。
/// </summary>
public sealed record EewLive
{
    public required string EventId { get; init; }
    /// <summary>第何報か(分からない時は 0)</summary>
    public int Serial { get; init; }
    public bool IsWarning { get; init; }
    public bool IsFinal { get; init; }
    public bool IsCancelled { get; init; }
    /// <summary>震源が仮定(PLUM 法など)</summary>
    public bool IsAssumption { get; init; }
    public string Hypocenter { get; init; } = "不明";
    public double? Magnitude { get; init; }
    public double? Depth { get; init; }
    /// <summary>予想最大震度(JMA 震度 x10、5弱=45 …。分からない時は -1)</summary>
    public int MaxScale { get; init; } = -1;
    public string MaxScaleLabel { get; init; } = "不明";
    public DateTimeOffset AnnouncedAt { get; init; }
    public DateTimeOffset? OriginTime { get; init; }
    /// <summary>監視している地域への主要動の到達予想(P2P地震情報の警報にだけある)</summary>
    public DateTimeOffset? ArrivalTime { get; init; }
    public IReadOnlyList<EewLiveArea> Areas { get; init; } = Array.Empty<EewLiveArea>();
    /// <summary>前の報からの最大予測震度の変化(«ほとんど変化なし» «最大予測震度が 1.0 以上大きくなった» など。Wolfx の MaxIntChange.String)</summary>
    public string? MaxIntChange { get; init; }
    /// <summary>変わった理由(«変化なし» «主としてＭが変化したため» など。Wolfx の MaxIntChange.Reason)</summary>
    public string? MaxIntChangeReason { get; init; }
}
