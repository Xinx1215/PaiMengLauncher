namespace PaiMengLauncher.Messages;

/// <summary>Raised after a game server conversion or same-region switch has committed.</summary>
public sealed record GameServerSchemeChangedMessage(string GameDir);
