namespace SourceFs;

/// <summary>How a branch interprets gameinfo.txt search paths.</summary>
public enum GameInfoDialect
{
    /// <summary>SDK 2013 / Orange Box / TF2 / GMod: explicit VPKs, |all_source_engine_paths|, custom/*.</summary>
    Sdk2013,
    /// <summary>Portal 2 / L4D2 / CS:GO / SFM / Strata: plain "Game" dirs with implicit pak01 (and DLC/update dirs).</summary>
    Modern,
}
