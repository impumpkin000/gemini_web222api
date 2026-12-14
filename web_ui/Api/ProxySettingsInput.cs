namespace web_ui.Api;

public sealed record ProxySettingsInput(
    bool Enabled,
    string? Address);
