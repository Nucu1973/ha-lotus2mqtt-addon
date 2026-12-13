namespace lotus2mqtt.Config;

public class LotusMqttConfig
{
    public string? Host { get; set; }

    public string? Username { get; set; }

    public string? Password { get; set; }

    public bool UseTls { get; set; }

    public int? Port { get; set; }
}