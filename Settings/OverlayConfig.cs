namespace NekoNoTe.Settings;

/// <summary>オーバーレイの部品 1 つ分(出すかどうかと、画面の中の位置)</summary>
public sealed class OverlayWidgetConfig
{
    public bool Enabled { get; set; }
    /// <summary>横の位置(0 = 左端、1 = 右端)</summary>
    public double Horizontal { get; set; }
    /// <summary>縦の位置(0 = 上端、1 = 下端)</summary>
    public double Vertical { get; set; }
}

/// <summary>ゲーム中などに画面の手前へ出すオーバーレイの設定(オーバーレイタブで変える)</summary>
public sealed class OverlayConfig
{
    /// <summary>濃さ(0.4〜1)</summary>
    public double Opacity { get; set; } = 0.92;
    /// <summary>大きさ(0.8〜1.5)</summary>
    public double Scale { get; set; } = 1.0;

    public OverlayWidgetConfig Performance { get; set; } = new() { Horizontal = 1, Vertical = 0.1 };
    /// <summary>パフォーマンスに出す項目(Cpu / Gpu / Vram / Memory / Disk / Network)</summary>
    public List<string> PerformanceItems { get; set; } = new() { "Cpu", "Gpu", "Memory", "Network" };

    public OverlayWidgetConfig Clock { get; set; } = new() { Horizontal = 1, Vertical = 0 };
    public bool ClockShowSeconds { get; set; }
    public bool ClockShowDate { get; set; } = true;

    public OverlayWidgetConfig PlayTime { get; set; } = new() { Horizontal = 0, Vertical = 0 };

    // ----- 地震 -----

    /// <summary>緊急地震速報のライブ表示(出ている間だけ。続報で中身が変わる)</summary>
    public OverlayWidgetConfig Eew { get; set; } = new() { Horizontal = 0.5, Vertical = 0.2 };   // 上の真ん中は津波の帯。その下に置く
    /// <summary>直近の地震(いつも出しておく小さな表示)</summary>
    public OverlayWidgetConfig LatestQuake { get; set; } = new() { Horizontal = 0, Vertical = 1 };
    /// <summary>震度分布のミニ地図(地震情報が届いた時に 30 秒)</summary>
    public OverlayWidgetConfig QuakeMap { get; set; } = new() { Horizontal = 1, Vertical = 1 };
    /// <summary>津波の帯(解除されるまで出し続ける)</summary>
    public OverlayWidgetConfig Tsunami { get; set; } = new() { Horizontal = 0.5, Vertical = 0 };
    /// <summary>地震情報を受信できていない時の印</summary>
    public OverlayWidgetConfig QuakeStatus { get; set; } = new() { Horizontal = 0, Vertical = 0.5 };
}
