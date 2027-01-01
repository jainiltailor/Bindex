using System.Net;
using System.Net.Sockets;
using Bindex.Data.Policies;
using Bindex.Data.Store;
using Bindex.Pipeline.Alerts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bindex.Pipeline.Tests.Alerts;

public class EmailAlertOptionsTests
{
    [Fact]
    public void AnEmptyHostMeansOffWithNoProblems()
    {
        var options = new EmailAlertOptions();

        Assert.False(options.IsConfigured);
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void ReportsEachProblemInPlainLanguage()
    {
        var options = new EmailAlertOptions { Host = "smtp.example.test", Port = 0, Security = "ssl", From = "not an address", Username = "bindex", MinimumSeverity = "urgent" };
        options.To.Add("ops@example.test");
        options.To.Add("nobody");

        var problems = options.Validate();

        Assert.Contains(problems, p => p.Contains("Port 0", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("Security must be one of", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("From must be", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("'nobody'", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("Password is empty", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("MinimumSeverity", StringComparison.Ordinal));
    }

    [Fact]
    public void ACompleteSetUpIsValid()
    {
        Assert.Empty(EmailAlertTests.Settings(25).Email.Validate());
    }
}

public class AlertRoutingTests
{
    [Fact]
    public void UnlistedRulesGoEverywhereListedRulesOnlyWhereTold()
    {
        var options = new PolicyOptions();
        options.Channels["unassigned-device"] = ["webhook"];
        options.Channels["unapproved-model"] = [];
        var findings = new[] { EmailAlertTests.Finding("leaver-holds-access", "high"), EmailAlertTests.Finding("unassigned-device", "low"), EmailAlertTests.Finding("unapproved-model", "high") };

        Assert.Equal(["leaver-holds-access", "unassigned-device"], AlertRouting.Select(options, AlertRouting.Webhook, findings).Select(f => f.RuleId));
        Assert.Equal(["leaver-holds-access"], AlertRouting.Select(options, AlertRouting.Email, findings).Select(f => f.RuleId));
    }

    [Fact]
    public void EmailSkipsFindingsBelowTheMinimumSeverity()
    {
        var options = new PolicyOptions();
        options.Email.MinimumSeverity = "high";
        var findings = new[] { EmailAlertTests.Finding("unassigned-device", "low"), EmailAlertTests.Finding("leaver-holds-access", "high") };

        Assert.Equal(["leaver-holds-access"], AlertRouting.Select(options, AlertRouting.Email, findings).Select(f => f.RuleId));
        Assert.Equal(2, AlertRouting.Select(options, AlertRouting.Webhook, findings).Count);
    }
}

public class EmailAlertTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 21, 9, 30, 0, TimeSpan.Zero);

    internal static PolicyOptions Settings(int port, string? username = "bindex", string? password = "smtp-pass-123")
    {
        var options = new PolicyOptions();
        options.Email.Host = "127.0.0.1";
        options.Email.Port = port;
        options.Email.Security = "none";
        options.Email.Username = username;
        options.Email.Password = password;
        options.Email.From = "Bindex <bindex@example.test>";
        options.Email.To.Add("security@example.test");
        options.Email.To.Add("ops@example.test");
        options.Email.WebAppUrl = "https://bindex.example.test/";
        return options;
    }

    internal static PolicyFinding Finding(string rule, string severity, string message = "Something needs a look.") => new()
    {
        Id = Guid.NewGuid(), RuleId = rule, SubjectId = Guid.NewGuid(), Severity = severity, Message = message, FirstSeenAt = At, LastSeenAt = At,
    };

    [Fact]
    public void ComposesSubjectBodyAndLinkWithHighestSeverityFirst()
    {
        var batch = new AlertBatch(At, [Finding("unassigned-device", "low", "CAM-1 has nobody assigned."), Finding("leaver-holds-access", "high", "Ann <script> still has access.")], 7, 2);

        using var message = EmailAlertChannel.Compose(Settings(25).Email, batch);

        Assert.Equal("[Bindex] 2 new findings (1 high or critical)", message.Subject);
        Assert.Equal(["security@example.test", "ops@example.test"], message.To.Mailboxes.Select(m => m.Address));
        var text = message.TextBody!;
        Assert.True(text.IndexOf("leaver-holds-access", StringComparison.Ordinal) < text.IndexOf("unassigned-device", StringComparison.Ordinal));
        Assert.Contains("Still open: 7. Resolved in this run: 2.", text, StringComparison.Ordinal);
        Assert.Contains("https://bindex.example.test/#/findings", text, StringComparison.Ordinal);
        Assert.Contains("Ann &lt;script&gt;", message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", message.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public void ListsAtMostFiftyFindingsAndCountsTheRest()
    {
        var batch = new AlertBatch(At, [.. Enumerable.Range(0, 60).Select(i => Finding("unassigned-device", "low", $"Device {i}"))], 0, 0);

        using var message = EmailAlertChannel.Compose(Settings(25).Email, batch);

        Assert.Equal(EmailAlertChannel.MaxListed, message.TextBody!.Split('\n').Count(l => l.StartsWith("[LOW]", StringComparison.Ordinal)));
        Assert.Contains("…and 10 more.", message.TextBody, StringComparison.Ordinal);
        Assert.Equal("[Bindex] 60 new findings", message.Subject);
    }

    [Fact]
    public async Task SendsThroughSmtpWithSignIn()
    {
        await using var server = new FakeSmtpServer();
        var channel = new EmailAlertChannel(Options.Create(Settings(server.Port)));

        await channel.SendAsync(new AlertBatch(At, [Finding("leaver-holds-access", "high")], 1, 0), CancellationToken.None);

        var mail = Assert.Single(server.Messages);
        Assert.Equal("bindex@example.test", mail.From);
        Assert.Equal(["security@example.test", "ops@example.test"], mail.To);
        Assert.Contains("Subject: [Bindex] 1 new finding (1 high or critical)", mail.Data, StringComparison.Ordinal);
        Assert.Equal("\0bindex\0smtp-pass-123", mail.AuthPlain);
    }

    [Fact]
    public async Task ATestMessageSaysSoAndNeedsNoFindings()
    {
        await using var server = new FakeSmtpServer();
        var options = Settings(server.Port, username: null, password: null);
        var alerts = new PolicyAlerts(null!, Options.Create(options), [new EmailAlertChannel(Options.Create(options))], NullLogger<PolicyAlerts>.Instance);

        var result = await alerts.SendTestAsync("email", At);

        Assert.True(result.Delivered, result.Error);
        var mail = Assert.Single(server.Messages);
        Assert.Contains("Subject: [Bindex] Test alert", mail.Data, StringComparison.Ordinal);
        Assert.Contains("Email alerts are working.", mail.Data, StringComparison.Ordinal);
        Assert.Null(mail.AuthPlain);
    }

    [Fact]
    public async Task ARefusedRecipientBecomesAReadableErrorWithoutThePassword()
    {
        await using var server = new FakeSmtpServer(refuseRecipients: true);
        var channel = new EmailAlertChannel(Options.Create(Settings(server.Port)));

        var error = await Assert.ThrowsAsync<AlertDeliveryException>(() => channel.SendAsync(new AlertBatch(At, [], 0, 0, IsTest: true), CancellationToken.None));

        Assert.Contains("refused", error.Message, StringComparison.Ordinal);
        Assert.Contains("550", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("smtp-pass-123", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnreachableServerBecomesAReadableError()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var channel = new EmailAlertChannel(Options.Create(Settings(port)));

        var error = await Assert.ThrowsAsync<AlertDeliveryException>(() => channel.SendAsync(new AlertBatch(At, [], 0, 0, IsTest: true), CancellationToken.None));

        Assert.StartsWith($"Could not deliver through 127.0.0.1:{port}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidSettingsAreReportedBeforeConnecting()
    {
        var options = Settings(25);
        options.Email.To.Clear();
        var channel = new EmailAlertChannel(Options.Create(options));

        var error = await Assert.ThrowsAsync<AlertDeliveryException>(() => channel.SendAsync(new AlertBatch(At, [], 0, 0, IsTest: true), CancellationToken.None));

        Assert.Equal("To needs at least one recipient.", error.Message);
        Assert.Contains("To needs at least one recipient.", channel.Problems);
    }

    [Fact]
    public void TheTargetShowsServerAndRecipientsButNoPassword()
    {
        var channel = new EmailAlertChannel(Options.Create(Settings(2525)));

        Assert.Equal("127.0.0.1:2525 to security@example.test, ops@example.test", channel.Target);
    }

    [Fact]
    public void TheWebhookTargetHidesThePath()
    {
        var options = new PolicyOptions { WebhookUrl = "https://hooks.example.test/T00/B00/secret-token" };
        using var http = new HttpClient();

        Assert.Equal("https://hooks.example.test/…", new WebhookAlertChannel(Options.Create(options), http).Target);
    }
}

public class PolicyAlertsChannelTests
{
    private sealed class RecordingChannel(string name, bool fail = false) : IAlertChannel
    {
        public string Name => name;

        public bool IsConfigured => true;

        public string? Target => null;

        public IReadOnlyList<string> Problems => [];

        public List<AlertBatch> Sent { get; } = [];

        public Task SendAsync(AlertBatch batch, CancellationToken ct)
        {
            Sent.Add(batch);
            return fail ? throw new AlertDeliveryException("down") : Task.CompletedTask;
        }
    }

    [Fact]
    public async Task UnknownAndUnconfiguredChannelsGiveAClearAnswer()
    {
        var alerts = new PolicyAlerts(null!, Options.Create(new PolicyOptions()), [new EmailAlertChannel(Options.Create(new PolicyOptions()))], NullLogger<PolicyAlerts>.Instance);

        Assert.Equal("This channel is not configured.", (await alerts.SendTestAsync("email", DateTimeOffset.UnixEpoch)).Error);
        Assert.Contains("no alert channel called 'pager'", (await alerts.SendTestAsync("pager", DateTimeOffset.UnixEpoch)).Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailingChannelReportsItsErrorOnTest()
    {
        var failing = new RecordingChannel("webhook", fail: true);
        var alerts = new PolicyAlerts(null!, Options.Create(new PolicyOptions()), [failing], NullLogger<PolicyAlerts>.Instance);

        var result = await alerts.SendTestAsync("WEBHOOK", DateTimeOffset.UnixEpoch);

        Assert.False(result.Delivered);
        Assert.Equal("down", result.Error);
        Assert.True(Assert.Single(failing.Sent).IsTest);
    }
}
