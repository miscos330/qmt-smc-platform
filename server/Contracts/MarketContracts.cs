using System.Text.Json.Serialization;

namespace XbyFund.Core.Contracts;

public sealed class OhlcvBarDto
{
    [JsonPropertyName("timestamp")] public long Timestamp { get; set; }
    [JsonPropertyName("open")] public double Open { get; set; }
    [JsonPropertyName("high")] public double High { get; set; }
    [JsonPropertyName("low")] public double Low { get; set; }
    [JsonPropertyName("close")] public double Close { get; set; }
    [JsonPropertyName("volume")] public double Volume { get; set; }
}

public sealed class StructureLineDto
{
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("bull")] public bool Bull { get; set; }
    [JsonPropertyName("level")] public double Level { get; set; }
    [JsonPropertyName("start_ts")] public long StartTs { get; set; }
    [JsonPropertyName("end_ts")] public long EndTs { get; set; }
    [JsonPropertyName("scale")] public string Scale { get; set; } = "internal";
}

public sealed class ZoneBoxDto
{
    [JsonPropertyName("type")] public string Type { get; set; } = "ob";
    [JsonPropertyName("bull")] public bool Bull { get; set; }
    [JsonPropertyName("top")] public double Top { get; set; }
    [JsonPropertyName("bottom")] public double Bottom { get; set; }
    [JsonPropertyName("start_ts")] public long StartTs { get; set; }
    [JsonPropertyName("end_ts")] public long EndTs { get; set; }
    [JsonPropertyName("active")] public bool Active { get; set; } = true;
    [JsonPropertyName("breaker")] public bool Breaker { get; set; }
    [JsonPropertyName("vol_ratio")] public double? VolumeRatio { get; set; }
    [JsonPropertyName("strength")] public double? Strength { get; set; }
}

public sealed class LiquidityPoolDto
{
    [JsonPropertyName("bull")] public bool Bull { get; set; }      // true=EQL (sell-side liquidity below), false=EQH (buy-side liquidity above)
    [JsonPropertyName("level")] public double Level { get; set; }
    [JsonPropertyName("start_ts")] public long StartTs { get; set; }
    [JsonPropertyName("end_ts")] public long EndTs { get; set; }
    [JsonPropertyName("touches")] public int Touches { get; set; }
    [JsonPropertyName("swept")] public bool Swept { get; set; }
    [JsonPropertyName("sweep_ts")] public long? SweepTs { get; set; }
}

public sealed class AtrPointDto
{
    [JsonPropertyName("timestamp")] public long Timestamp { get; set; }
    [JsonPropertyName("value")] public double Value { get; set; }
    [JsonPropertyName("stop_long")] public double StopLong { get; set; }
}

public sealed class ClientBarsReport
{
    [JsonPropertyName("req_id")] public string ReqId { get; set; } = "";
    [JsonPropertyName("symbol")] public string Symbol { get; set; } = "";
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("period")] public string Period { get; set; } = "60m";
    [JsonPropertyName("bars")] public List<OhlcvBarDto> Bars { get; set; } = new();
    [JsonPropertyName("structures")] public List<StructureLineDto>? Structures { get; set; }
    [JsonPropertyName("obs")] public List<ZoneBoxDto>? Obs { get; set; }
    [JsonPropertyName("fvgs")] public List<ZoneBoxDto>? Fvgs { get; set; }
    [JsonPropertyName("liquidity_pools")] public List<LiquidityPoolDto>? LiquidityPools { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
}

public sealed class MarketBarsPayload
{
    [JsonPropertyName("ok")] public bool Ok { get; set; } = true;
    [JsonPropertyName("symbol")] public string Symbol { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("period")] public string Period { get; set; } = "60m";
    [JsonPropertyName("source")] public string Source { get; set; } = "unavailable";
    [JsonPropertyName("source_client")] public string? SourceClient { get; set; }
    [JsonPropertyName("quality_status")] public string QualityStatus { get; set; } = "ok";
    [JsonPropertyName("fetched_at")] public long FetchedAt { get; set; }
    [JsonPropertyName("msg")] public string? Msg { get; set; }
    [JsonPropertyName("bars")] public List<OhlcvBarDto> Bars { get; set; } = new();
    [JsonPropertyName("structures")] public List<StructureLineDto> Structures { get; set; } = new();
    [JsonPropertyName("obs")] public List<ZoneBoxDto> Obs { get; set; } = new();
    [JsonPropertyName("fvgs")] public List<ZoneBoxDto> Fvgs { get; set; } = new();
    [JsonPropertyName("liquidity_pools")] public List<LiquidityPoolDto> LiquidityPools { get; set; } = new();
    [JsonPropertyName("atr")] public List<AtrPointDto> Atr { get; set; } = new();
}
