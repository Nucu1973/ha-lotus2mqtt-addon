using System.Text.Json;
using CommandLine;
using lotus2mqtt.LotusApi;
using Microsoft.Extensions.Logging;

namespace lotus2mqtt.Commands;

/// <summary>
/// Sign-in without a terminal, for the Home Assistant add-on.
/// Step 1: email + captcha result given -> Lotus emails a code (marker file written).
/// Step 2: code given -> sign in and keep the tokens in the config file.
/// Exit codes: 0 signed in, 10 waiting for the emailed code, 11 waiting for a captcha.
/// </summary>
[Verb("headless-login", HelpText = "sign in without prompts (add-on)")]
public class HeadlessLoginCommand : BaseCommand
{
    [Option("email")] public string? Email { get; set; }
    [Option("captcha")] public string? Captcha { get; set; }
    [Option("code")] public string? Code { get; set; }
    [Option("state")] public string StateFile { get; set; } = "/data/code_sent";

    private const string LogFile = "/homeassistant/lotus2mqtt/log.yaml";

    private static void Say(string message)
    {
        var line = $"{DateTimeOffset.Now:HH:mm:ss} {message}";
        Console.WriteLine(line);
        try { File.AppendAllText(LogFile, "# " + line.Replace("\n", "\n# ") + "\n"); } catch { /* log mirror is best effort */ }
    }

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        try { return await RunCoreAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Say($"lotus2mqtt: sign-in step failed: {ex.GetType().Name}: {ex.Message}");
            return 12;
        }
    }

    private async Task<int> RunCoreAsync(CancellationToken cancellationToken)
    {
        await InitAsync(cancellationToken);

        // A different email in the options means a different Lotus account: forget the saved sign-in.
        var saved = Config.Account.Email;
        if (!String.IsNullOrWhiteSpace(Email) && !String.IsNullOrWhiteSpace(saved)
            && !String.Equals(saved.Trim(), Email.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            Say("lotus2mqtt: email changed, signing in again with the new account");
            Config.Account.Token = null;
            Config.Account.AccessToken = null;
            Config.Account.RefreshToken = null;
        }

        if (!String.IsNullOrEmpty(Config.Account.Token) && await CheckTokenAsync(cancellationToken))
        {
            if (!await CheckAccessTokenAsync(cancellationToken))
                await GetAuthTokenAsync(cancellationToken);
            File.Delete(StateFile);
            Say("lotus2mqtt: signed in to Lotus");
            return 0;
        }

        if (String.IsNullOrWhiteSpace(Email))
        {
            Say("lotus2mqtt: set 'email' in the add-on configuration");
            return 11;
        }

        GeetestCaptchaResult? geetest = null;
        if (!String.IsNullOrWhiteSpace(Captcha))
        {
            try { geetest = JsonSerializer.Deserialize<GeetestCaptchaResult>(Captcha.Trim()); }
            catch (JsonException) { geetest = null; }
        }
        var usedLot = File.Exists(StateFile) ? (await File.ReadAllTextAsync(StateFile, cancellationToken)).Trim() : null;
        var newCaptcha = geetest?.LotNumber is not null && geetest.LotNumber != usedLot;

        if (usedLot is not null && !newCaptcha && !String.IsNullOrWhiteSpace(Code))
        {
            try
            {
                var response = await LotusClient.LoginAsync(new LoginRequest { Email = Email.Trim(), Code = Code.Trim() }, cancellationToken);
                LotusClient.SetToken(response.Token);
                Config.Account.Email = response.Email;
                Config.Account.Token = response.Token;
                await SaveConfigAsync(cancellationToken);
                await GetAuthTokenAsync(cancellationToken);
                File.Delete(StateFile);
                Say("lotus2mqtt: signed in to Lotus. You can now clear 'captcha' and 'code' in the add-on configuration.");
                return 0;
            }
            catch (LotusHttpException ex)
            {
                File.Delete(StateFile);
                Say($"lotus2mqtt: Lotus did not accept the code (code {ex.Response?.Code}: {ex.Message}). Paste a fresh captcha, clear 'code' and restart.");
                return 11;
            }
        }

        if (!newCaptcha)
        {
            if (usedLot is not null)
                Say("lotus2mqtt: waiting for the emailed code. Put it in 'code' and restart. No email? Paste a fresh captcha (it will ask Lotus again) and restart.");
            else
                Say("lotus2mqtt: open https://zivillian.github.io/lotus2mqtt/ , press the blue copy button, paste the result into 'captcha' in the add-on configuration (leave 'code' empty) and restart the add-on.");
            return usedLot is null ? 11 : 10;
        }

        Say($"lotus2mqtt: asking Lotus to email a code to {MaskEmail(Email.Trim())}");
        var answer = await LotusClient.GetCaptchaRawAsync(new GetCaptchaRequest
        {
            Email = Email.Trim(),
            CaptchaOutput = geetest!.CaptchaOutput,
            GenTime = geetest.GenTime,
            LotNumber = geetest.LotNumber,
            PassToken = geetest.PassToken,
        }, cancellationToken);
        Say($"lotus2mqtt: Lotus answered: HTTP {answer.Status} {answer.Body}");
        LotuscarsResponse? parsed = null;
        try { parsed = JsonSerializer.Deserialize<LotuscarsResponse>(answer.Body); } catch (JsonException) { }
        if (parsed?.Success != true)
        {
            Say("lotus2mqtt: Lotus refused the request (see answer above). Paste a fresh captcha and restart.");
            return 11;
        }
        await File.WriteAllTextAsync(StateFile, geetest!.LotNumber, cancellationToken);
        Say("lotus2mqtt: Lotus has emailed you a code. Put it in 'code' in the add-on configuration and restart the add-on.");
        return 10;
    }

    private static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        return at > 1 ? email[0] + new string('*', at - 1) + email[at..] : email;
    }
}
