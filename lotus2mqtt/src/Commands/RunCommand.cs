using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommandLine;
using lotus2mqtt.LotusApi;
using lotus2mqtt.Mqtt;
using Microsoft.Extensions.Logging;
using MQTTnet;

namespace lotus2mqtt.Commands;

[Verb("run", true)]
public class RunCommand : BaseCommand
{
    [Option('i', "interval", Default = 10, HelpText = "polling interval")]
    public int Intervall { get; set; }

    // Read-only build for Home Assistant: the car is never sent commands.
    // Comfort commands (climate, seat heating, steering-wheel heating) are on only with the add-on option allow_climate; raw stays removed.
    private static readonly bool EnableCommands = Environment.GetEnvironmentVariable("LOTUS_ALLOW_CLIMATE") == "true";

    // Flash lights / horn ("find my car") have their own switch, the add-on option allow_horn_flash (off by default).
    private static readonly bool EnableSignals = Environment.GetEnvironmentVariable("LOTUS_ALLOW_SIGNAL") == "true";
    private static readonly string[] SignalCommands = ["flash", "horn", "horn_flash", "signal_test"];
    private static readonly TimeSpan SignalSpacing = TimeSpan.FromSeconds(5);
    private DateTimeOffset _lastSignal = DateTimeOffset.MinValue;

    // Calls to the Lotus cloud are made one at a time: the poll loop and the
    // MQTT commands share one HttpClient whose token header can change.
    private readonly SemaphoreSlim _api = new(1, 1);
    private string[] _cars = [];
    private IMqttClient? _mqtt;

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        await InitAsync(cancellationToken);
        if (!await CheckTokenAsync(cancellationToken))
        {
            Log.LogError("Token expired - please run configure");
            return -1;
        }
        if (!await CheckAccessTokenAsync(cancellationToken))
        {
            await GetAuthTokenAsync(cancellationToken);
        }
        if (!await CheckAccessTokenAsync(cancellationToken))
        {
            Log.LogError("AccessToken expired - please run configure");
            return -2;
        }

        if (Config.Account.UserId is null)
        {
            Log.LogError("UserId missing - please run configure");
            return -3;
        }
        string userId = Config.Account.UserId;

        _cars = await GetCarsAsync(cancellationToken);
        foreach (var car in _cars)
        {
            await TrySelectVehicleAsync(car, cancellationToken);
        }
        using var mqtt = await ConnectMqttAsync(cancellationToken);
        _mqtt = mqtt;

        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Intervall));
            var failures = 0;
            while (!cancellationToken.IsCancellationRequested)
            {
                foreach (var car in _cars)
                {
                    await _api.WaitAsync(cancellationToken);
                    try
                    {
                        await CallWithRecoveryAsync(car, () => PublishStatusAsync(car, userId, mqtt, cancellationToken), cancellationToken);
                        failures = 0;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // One failed poll no longer stops the program; after 12 failures
                        // in a row it does, so Docker restarts it with a fresh login.
                        failures++;
                        Log.LogError(ex, "status poll failed ({Failures} in a row)", failures);
                        if (failures >= 12) return -4;
                    }
                    finally
                    {
                        _api.Release();
                    }
                }
                await timer.WaitForNextTickAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            //ignore
        }
        return 0;
    }

    /// <summary>
    /// Runs a cloud call and repairs the two known session problems once:
    /// an expired access token (1402) and "Current vehicle is not in use".
    /// </summary>
    private async Task CallWithRecoveryAsync(string vin, Func<Task> call, CancellationToken cancellationToken)
    {
        try
        {
            await call();
        }
        catch (EcloudHttpException ex) when (ex.Response?.Code == "1402")
        {
            Log.LogWarning("access token expired - requesting a new one");
            await GetAuthTokenAsync(cancellationToken);
            EcloudClient.SetToken(Config.Account.AccessToken);
            await call();
        }
        catch (EcloudHttpException ex) when (IsVehicleNotInUse(ex))
        {
            Log.LogWarning("vehicle not in use - selecting it again");
            await TrySelectVehicleAsync(vin, cancellationToken);
            await call();
        }
    }

    private static bool IsVehicleNotInUse(EcloudHttpException ex)
    {
        var code = ex.Response?.Code;
        return code == "8006" || code == "4038"
               || ex.Message.Contains("not in use", StringComparison.OrdinalIgnoreCase);
    }

    private async Task TrySelectVehicleAsync(string vin, CancellationToken cancellationToken)
    {
        if (String.IsNullOrEmpty(Config.Account.AccessToken)) return;
        try
        {
            await EcloudClient.SelectVehicleAsync(vin, Config.Account.AccessToken, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.LogWarning(ex, "selecting vehicle failed");
        }
    }

    private async Task PublishStatusAsync(string vin, string userId, IMqttClient mqtt, CancellationToken cancellationToken)
    {
        var status = await EcloudClient.GetVehicleStatusAsync(vin, userId, cancellationToken);
        await PublishAsync(mqtt, $"lotus/{vin}", status.VehicleStatus, cancellationToken);

        var soc = await EcloudClient.GetVehicleStatusSocAsync(vin, cancellationToken);
        var message = new MqttApplicationMessageBuilder()
            .WithTopic($"lotus/{vin}/soc/soc")
            .WithPayload(soc.Soc)
            .Build();
        await mqtt.PublishAsync(message, cancellationToken);
        message = new MqttApplicationMessageBuilder()
            .WithTopic($"lotus/{vin}/soc/socTime")
            .WithPayload(soc.SocTime)
            .Build();
        await mqtt.PublishAsync(message, cancellationToken);
    }

    private async Task PublishAsync(IMqttClient mqtt, string topic, JsonNode? node, CancellationToken cancellationToken)
    {
        string? payload = null;
        if (node is not null)
        {
            switch (node.GetValueKind())
            {
                case JsonValueKind.Object:
                    var json = node.AsObject();
                    foreach (var property in json)
                    {
                        await PublishAsync(mqtt, $"{topic}/{property.Key}", property.Value, cancellationToken);
                    }

                    return;
                case JsonValueKind.String:
                    payload = node.GetValue<string>();
                    break;
                case JsonValueKind.Number:
                case JsonValueKind.Array:
                    payload = node.ToJsonString();
                    break;
                case JsonValueKind.True:
                case JsonValueKind.False:
                    payload = node.GetValue<bool>().ToString().ToLower();
                    break;
                case JsonValueKind.Null:
                    payload = null;
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        var message = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(payload)
            .Build();
        await mqtt.PublishAsync(message, cancellationToken);
    }

    // ---- remote commands --------------------------------------------------
    //
    // lotus/<vin>/cmd/steering_wheel_heat   ON | OFF
    // lotus/<vin>/cmd/seat_heat_driver      0 | 1 | 2 | 3
    // lotus/<vin>/cmd/seat_heat_passenger   0 | 1 | 2 | 3
    // lotus/<vin>/cmd/climate               OFF | ON | 16-28 (target temperature, runs 15 minutes)
    // lotus/<vin>/cmd/flash                 (any payload) flash the lights          } only with the option
    // lotus/<vin>/cmd/horn                  (any payload) sound the horn            } allow_horn_flash;
    // lotus/<vin>/cmd/horn_flash            (any payload) horn and lights together  } at most one every 5 s
    // lotus/<vin>/cmd/signal_test           JSON {"value":"light-flash","duration":0,"serviceId":"RHL","key":"rhl","command":"start"}
    //                                       every field optional; for finding the values a Lotus accepts.
    //                                       Limited to the horn/light service, so it cannot reach doors, windows or anything else.
    // The raw command stays removed.
    //
    // The cloud's answer goes to lotus/<vin>/cmd_result. "success" there only means the
    // cloud accepted the request; whether the car acted shows in the status fields
    // (steerWhlHeatingSts, drvHeatSts, passHeatingSts) on the next polls.
    // Retained messages are ignored, so a command can never fire again after a restart.

    private async Task OnMessageAsync(string topic, string payload, CancellationToken cancellationToken)
    {
        var parts = topic.Split('/');
        if (parts.Length != 4 || parts[0] != "lotus" || parts[2] != "cmd") return;
        var vin = parts[1];
        var name = parts[3];
        if (!_cars.Contains(vin))
        {
            Log.LogWarning("command for unknown vin ignored");
            return;
        }

        var result = new JsonObject
        {
            ["command"] = name,
            ["payload"] = payload,
            ["time"] = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
        };
        try
        {
            var isSignal = SignalCommands.Contains(name);
            var body = (isSignal ? EnableSignals : EnableCommands) ? BuildCommand(name, payload) : null;
            if (!(isSignal ? EnableSignals : EnableCommands))
            {
                result["success"] = false;
                result["message"] = isSignal
                    ? "flash and horn are off (add-on option allow_horn_flash)"
                    : "comfort commands are off (add-on option allow_climate)";
            }
            else if (body is null)
            {
                result["success"] = false;
                result["message"] = "unknown command or payload";
            }
            else if (isSignal && DateTimeOffset.Now - _lastSignal < SignalSpacing)
            {
                result["success"] = false;
                result["message"] = "too soon after the previous flash/horn command";
            }
            else
            {
                if (isSignal) _lastSignal = DateTimeOffset.Now;
                await _api.WaitAsync(cancellationToken);
                try
                {
                    await TrySelectVehicleAsync(vin, cancellationToken);
                    JsonNode? data = null;
                    await CallWithRecoveryAsync(vin, async () => data = await SendWithRetryAsync(vin, body, cancellationToken), cancellationToken);
                    result["success"] = true;
                    result["data"] = data?.DeepClone();
                }
                finally
                {
                    _api.Release();
                }
                result["request"] = body.DeepClone();
            }
        }
        catch (EcloudHttpException ex)
        {
            result["success"] = false;
            result["code"] = ex.Response?.Code;
            result["message"] = ex.Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result["success"] = false;
            result["message"] = ex.Message;
        }

        if (result["request"] is JsonObject req) req.Remove("userId");
        Log.LogWarning("command {Name} {Payload} -> {Result}", name, payload, result["success"]);
        if (_mqtt is not null)
        {
            var answer = new MqttApplicationMessageBuilder()
                .WithTopic($"lotus/{vin}/cmd_result")
                .WithPayload(result.ToJsonString())
                .Build();
            await _mqtt.PublishAsync(answer, cancellationToken);
        }
    }

    /// <summary>
    /// The car takes one command at a time; code 8070 means the previous one is
    /// still running, so wait and try once more.
    /// </summary>
    private async Task<JsonNode?> SendWithRetryAsync(string vin, JsonObject body, CancellationToken cancellationToken)
    {
        Stamp(body);
        try
        {
            return await EcloudClient.SendTelematicsAsync(vin, body, cancellationToken);
        }
        catch (EcloudHttpException ex) when (ex.Response?.Code == "8070")
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            Stamp(body);
            return await EcloudClient.SendTelematicsAsync(vin, body, cancellationToken);
        }
    }

    private void Stamp(JsonObject body)
    {
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        if (body.ContainsKey("timeStamp")) body["timeStamp"] = now;
        else body["timestamp"] = now;
        if (!body.ContainsKey("userId")) body["userId"] = Config.Account.UserId;
    }

    private static JsonObject? BuildCommand(string name, string payload)
    {
        switch (name)
        {
            case "raw":
                return null; // removed in the add-on: arbitrary telematics requests are too risky
            case "steering_wheel_heat":
            {
                var on = payload.Equals("ON", StringComparison.OrdinalIgnoreCase) || payload == "1";
                var off = payload.Equals("OFF", StringComparison.OrdinalIgnoreCase) || payload == "0";
                if (!on && !off) return null;
                return Rce2(on ? "start" : "stop", on ? 48 : 0, ("rce.heat", "steering_wheel"));
            }
            case "climate":
            {
                // OFF, or a target temperature (16-28 degrees C, ON = 22).
                if (payload.Equals("OFF", StringComparison.OrdinalIgnoreCase) || payload == "0")
                {
                    return Rce2("stop", 0, ("rce.conditioner", "1"), ("rce.temp", "22.0"));
                }
                var temp = 22.0;
                if (!payload.Equals("ON", StringComparison.OrdinalIgnoreCase)
                    && !double.TryParse(payload.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out temp))
                {
                    return null;
                }
                if (temp < 16 || temp > 28) return null;
                temp = Math.Round(temp * 2) / 2;
                return Rce2("start", 15, ("rce.conditioner", "1"), ("rce.temp", temp.ToString("0.0", CultureInfo.InvariantCulture)));
            }
            case "seat_heat_driver":
            case "seat_heat_passenger":
            {
                if (!int.TryParse(payload, out var level) || level < 0 || level > 3) return null;
                var seat = name == "seat_heat_driver" ? "front-left" : "front-right";
                return Rce2(level > 0 ? "start" : "stop", 90, ("rce.level", level.ToString(CultureInfo.InvariantCulture)), ("rce.heat", seat));
            }
            // Horn and lights: service "RHL", as on the sister cars of the same cloud platform (smart, Zeekr).
            case "flash":
                return Telematics("RHL", "start", 0, ("rhl", "light-flash"));
            case "horn":
                return Telematics("RHL", "start", 0, ("rhl", "horn"));
            case "horn_flash":
                return Telematics("RHL", "start", 0, ("rhl", "horn-light-flash"));
            case "signal_test":
                return BuildSignalTest(payload);
            default:
                return null;
        }
    }

    /// <summary>
    /// A horn/light request with values chosen by the caller, for finding what a Lotus accepts
    /// without rebuilding the add-on. Everything is checked against short allow-lists, so this
    /// can only ever address the horn/light service.
    /// </summary>
    private static JsonObject? BuildSignalTest(string payload)
    {
        JsonObject? json;
        try
        {
            json = JsonNode.Parse(payload) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
        if (json is null) return null;

        string Text(string name, string fallback) =>
            json[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;

        var serviceId = Text("serviceId", "RHL");
        var command = Text("command", "start");
        var key = Text("key", "rhl");
        var value = Text("value", "light-flash");
        var duration = 0;
        if (json["duration"] is JsonValue d && !d.TryGetValue(out duration)) return null;

        if (serviceId != "RHL" && serviceId != "RHL_2") return null;
        if (command != "start" && command != "stop") return null;
        if (key != "rhl" && !key.StartsWith("rhl.", StringComparison.Ordinal)) return null;
        if (key.Length > 30 || !key.All(c => c is >= 'a' and <= 'z' or '.' or '_')) return null;
        if (value.Length is < 1 or > 40 || !value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')) return null;
        if (duration < 0 || duration > 30) return null;
        return Telematics(serviceId, command, duration, (key, value));
    }

    private static JsonObject Rce2(string command, int duration, params (string Key, string Value)[] parameters)
        => Telematics("RCE_2", command, duration, parameters);

    private static JsonObject Telematics(string serviceId, string command, int duration, params (string Key, string Value)[] parameters)
    {
        var list = new JsonArray();
        foreach (var (key, value) in parameters)
        {
            list.Add(new JsonObject { ["key"] = key, ["value"] = value });
        }
        return new JsonObject
        {
            ["command"] = command,
            ["creator"] = "tc",
            ["operationScheduling"] = new JsonObject
            {
                ["duration"] = duration,
                ["interval"] = 0,
                ["occurs"] = 1,
                ["recurrentOperation"] = false,
            },
            ["serviceId"] = serviceId,
            ["serviceParameters"] = list,
        };
    }

    private async Task<string[]> GetCarsAsync(CancellationToken cancellationToken)
    {
        var cars = await LotusClient.GetControlCars(cancellationToken);
        return cars.Select(x => x.VIN).Where(x => x is not null).OfType<string>().ToArray();
    }

    private async Task<IMqttClient> ConnectMqttAsync(CancellationToken cancellationToken)
    {
        var factory = new MqttClientFactory(new MqttLogger(LoggerFactory));
        var client = factory.CreateMqttClient();
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(Config.Mqtt.Host, Config.Mqtt.Port)
            .WithTlsOptions(new MqttClientTlsOptions { UseTls = Config.Mqtt.UseTls });
        if (!String.IsNullOrEmpty(Config.Mqtt.Username) && !String.IsNullOrEmpty(Config.Mqtt.Password))
        {
            builder = builder.WithCredentials(Config.Mqtt.Username, Config.Mqtt.Password);
        }

        var subscribe = new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter("lotus/+/cmd/+")
            .Build();

        client.DisconnectedAsync += async e =>
        {
            if (e.ClientWasConnected)
            {
                if (cancellationToken.IsCancellationRequested) return;
                await client.ConnectAsync(client.Options, cancellationToken);
                // A reconnect starts a clean session, so subscribe again.
                if (EnableCommands || EnableSignals) await client.SubscribeAsync(subscribe, cancellationToken);
            }
        };

        client.ApplicationMessageReceivedAsync += e =>
        {
            // Copy topic and payload now: the message buffer is not ours after this handler returns.
            var msg = e.ApplicationMessage;
            if (!(EnableCommands || EnableSignals) || msg.Retain) return Task.CompletedTask;
            var topic = msg.Topic;
            var payload = (msg.ConvertPayloadToString() ?? "").Trim();
            // Handled off the receive loop, so a slow cloud call cannot block MQTT.
            _ = Task.Run(async () =>
            {
                try
                {
                    await OnMessageAsync(topic, payload, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.LogError(ex, "handling command failed");
                }
            }, cancellationToken);
            return Task.CompletedTask;
        };

        await client.ConnectAsync(builder.Build(), cancellationToken);
        if (!EnableCommands && !EnableSignals)
        {
            Log.LogWarning("read-only: remote commands are off (allow_climate and allow_horn_flash are false)");
            return client;
        }
        Log.LogWarning("commands: comfort {Comfort}, flash/horn {Signal}", EnableCommands ? "on" : "off", EnableSignals ? "on" : "off");
        var subscribed = await client.SubscribeAsync(subscribe, cancellationToken);
        foreach (var item in subscribed.Items)
        {
            Log.LogWarning("subscribed to {Topic}: {Result}", item.TopicFilter.Topic, item.ResultCode);
        }
        return client;
    }
}
