using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using RechnungsWerk.Core.Mail;

namespace RechnungsWerk.Tests;

/// <summary>Versand über Microsoft Graph gegen eine nachgestellte Gegenstelle; ihre Fehlerantworten sind echte von Microsoft.</summary>
public sealed class Microsoft365MailSenderTests
{
    private const string Secret = "geheim~abc.DEF-123_xyz";

    private static readonly Microsoft365ConnectionSettings Settings = new()
    {
        TenantId = "0f6d3f2e-8a7b-4c1d-9e55-3a2b1c0d9e8f",
        ClientId = "5b1c2d3e-4f50-4a6b-8c7d-9e0f1a2b3c4d",
        ClientSecret = Secret,
        SenderName = "Müller & Söhne GmbH",
        SenderEmail = "rechnung@muster.example",
    };

    private static readonly byte[] File = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x00, 0xFF, 0x0D, 0x0A];

    private static OutgoingMail Mail() =>
        new("einkauf@kunde.example", "Kim Muster", "Rechnung RE-1 über 95,00 €", "Guten Tag,\n\nanbei die Rechnung.", [new MailAttachment("RE-1.pdf", "application/pdf", File)]);

    [Fact]
    public async Task Microsoft_gets_an_umlaut_domain_in_its_ascii_form()
    {
        using var microsoft = new FakeMicrosoft();

        await microsoft.Sender().SendAsync(Settings with { SenderEmail = "rechnung@müller-bau.example" }, Mail(), TestContext.Current.CancellationToken);

        Assert.Equal("POST https://graph.microsoft.com/v1.0/users/rechnung%40xn--mller-bau-q9a.example/sendMail", microsoft.Requests[1].Line);
    }

    [Fact]
    public async Task The_mail_goes_out_as_the_app_with_exactly_the_attached_file()
    {
        var ct = TestContext.Current.CancellationToken;
        using var microsoft = new FakeMicrosoft();

        await microsoft.Sender().SendAsync(Settings, Mail(), ct);

        var token = microsoft.Requests[0];
        Assert.Equal("POST https://login.microsoftonline.com/0f6d3f2e-8a7b-4c1d-9e55-3a2b1c0d9e8f/oauth2/v2.0/token", token.Line);
        Assert.Equal("application/x-www-form-urlencoded", token.ContentType);
        var fields = token.Body.Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => WebUtility.UrlDecode(p[1]));
        Assert.Equal("client_credentials", fields["grant_type"]);
        Assert.Equal("https://graph.microsoft.com/.default", fields["scope"]);
        Assert.Equal(Settings.ClientId, fields["client_id"]);
        Assert.Equal(Secret, fields["client_secret"]);

        var send = microsoft.Requests[1];
        Assert.Equal("POST https://graph.microsoft.com/v1.0/users/rechnung%40muster.example/sendMail", send.Line);
        Assert.Equal("Bearer zugang-1", send.Authorization);
        Assert.Equal("text/plain", send.ContentType);
        using var bytes = new MemoryStream(Convert.FromBase64String(send.Body));
        var message = await MimeMessage.LoadAsync(bytes, ct);
        Assert.Equal("Müller & Söhne GmbH", Assert.Single(message.From.Mailboxes).Name);
        Assert.Equal("rechnung@muster.example", Assert.Single(message.From.Mailboxes).Address);
        Assert.Equal("einkauf@kunde.example", Assert.Single(message.To.Mailboxes).Address);
        Assert.Equal("Rechnung RE-1 über 95,00 €", message.Subject);
        Assert.Contains("anbei die Rechnung", message.TextBody);
        var attachment = Assert.IsType<MimePart>(Assert.Single(message.Attachments));
        Assert.Equal("RE-1.pdf", attachment.FileName);
        using var content = new MemoryStream();
        await attachment.Content!.DecodeToAsync(content, ct);
        Assert.Equal(File, content.ToArray());
    }

    [Fact]
    public async Task A_mailbox_with_another_login_name_is_addressed_by_that_name()
    {
        using var microsoft = new FakeMicrosoft();

        await microsoft.Sender().SendAsync(Settings with { Mailbox = " rechnung@muster.onmicrosoft.com " }, Mail(), TestContext.Current.CancellationToken);

        Assert.EndsWith("/users/rechnung%40muster.onmicrosoft.com/sendMail", microsoft.Requests[1].Line);
    }

    [Theory]
    [InlineData(90002, "AADSTS90002: Tenant '0f6d3f2e' not found. Check to make sure you have the correct tenant ID.", "Verzeichnis-ID")]
    [InlineData(900023, "AADSTS900023: Specified tenant identifier 'x' is neither a valid DNS name, nor a valid external domain.", "Verzeichnis-ID")]
    [InlineData(700016, "AADSTS700016: Application with identifier '5b1c' was not found in the directory 'Muster'.", "Anwendungs-ID")]
    [InlineData(7000215, "AADSTS7000215: Invalid client secret provided.", "„Wert“")]
    [InlineData(7000222, "AADSTS7000222: The provided client secret keys for app '5b1c' are expired.", "abgelaufen")]
    [InlineData(7000112, "AADSTS7000112: Application '5b1c'(RechnungsWerk) is disabled.", "deaktiviert")]
    [InlineData(53003, "AADSTS53003: Access has been blocked by Conditional Access policies.", "bedingten Zugriff")]
    public async Task A_refused_login_says_which_entry_is_wrong(int code, string description, string expected)
    {
        using var microsoft = new FakeMicrosoft();
        microsoft.TokenAnswer = (HttpStatusCode.BadRequest,
            $$"""{"error":"invalid_client","error_description":"{{description}} Trace ID: 2286f09d Correlation ID: e9881552 Timestamp: 2026-12-23 11:19:46Z","error_codes":[{{code}}]}""");

        var error = await Assert.ThrowsAsync<MailSendException>(() => microsoft.Sender().SendAsync(Settings, Mail(), TestContext.Current.CancellationToken));

        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("Trace ID", error.Message);
        Assert.DoesNotContain(Secret, error.ToString());
        Assert.Single(microsoft.Requests);
    }

    [Fact]
    public async Task An_unknown_login_error_is_quoted_without_its_tracking_numbers()
    {
        using var microsoft = new FakeMicrosoft();
        microsoft.TokenAnswer = (HttpStatusCode.BadRequest,
            """{"error":"invalid_request","error_description":"AADSTS99999: Something new. Trace ID: 2286f09d Correlation ID: e9881552","error_codes":[99999]}""");

        var error = await Assert.ThrowsAsync<MailSendException>(() => microsoft.Sender().SendAsync(Settings, Mail(), TestContext.Current.CancellationToken));

        Assert.EndsWith("AADSTS99999: Something new.", error.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "InvalidAuthenticationToken", "Lifetime validation failed.", "Versuch es")]
    [InlineData(HttpStatusCode.Forbidden, "ErrorAccessDenied", "Access is denied. Check credentials and try again.", "„Mail.Send“")]
    [InlineData(HttpStatusCode.Forbidden, "ErrorSendAsDenied", "The user account which was used to submit this request does not have the right to send mail on behalf of the specified sending account.", "Absenderadresse")]
    [InlineData(HttpStatusCode.NotFound, "ErrorInvalidUser", "The requested user 'rechnung@muster.example' is invalid.", "„rechnung@muster.example“")]
    [InlineData(HttpStatusCode.NotFound, "MailboxNotEnabledForRESTAPI", "The mailbox is either inactive, soft-deleted, or is hosted on-premise.", "„rechnung@muster.example“")]
    [InlineData(HttpStatusCode.BadRequest, "BadRequest", "The maximum request length supported is 4MB.", "zu groß")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "RequestEntityTooLarge", "", "zu groß")]
    [InlineData(HttpStatusCode.TooManyRequests, "ApplicationThrottled", "Application is over its MailboxConcurrency limit.", "in ein paar Minuten")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "UnknownError", "", "in ein paar Minuten")]
    [InlineData(HttpStatusCode.BadRequest, "ErrorInvalidRecipients", "At least one recipient is not valid.", "Empfänger")]
    [InlineData(HttpStatusCode.BadRequest, "ErrorNeu", "Something new happened.", "400, ErrorNeu): Something new happened.")]
    public async Task A_refused_mail_says_what_helps(HttpStatusCode status, string code, string message, string expected)
    {
        using var microsoft = new FakeMicrosoft();
        microsoft.SendAnswer = (status, $$$$"""{"error":{"code":"{{{{code}}}}","message":"{{{{message}}}}","innerError":{"request-id":"7a644280"}}}""");

        var error = await Assert.ThrowsAsync<MailSendException>(() => microsoft.Sender().SendAsync(Settings, Mail(), TestContext.Current.CancellationToken));

        Assert.Contains(expected, error.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "<html>kein JSON</html>")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, "[1,2]")]
    [InlineData(HttpStatusCode.Redirect, "")]
    public async Task An_answer_nobody_expected_is_an_error_and_not_a_crash(HttpStatusCode status, string body)
    {
        using var microsoft = new FakeMicrosoft();
        microsoft.TokenAnswer = (status, body);

        var error = await Assert.ThrowsAsync<MailSendException>(() => microsoft.Sender().SendAsync(Settings, Mail(), TestContext.Current.CancellationToken));

        Assert.Contains("Microsoft", error.Message);
    }

    [Fact]
    public async Task Without_a_connection_the_message_names_the_place_that_cannot_be_reached()
    {
        using var microsoft = new FakeMicrosoft { Failure = new HttpRequestException(HttpRequestError.NameResolutionError, "No such host is known.") };
        var offline = await Assert.ThrowsAsync<MailSendException>(() => microsoft.Sender().SendAsync(Settings, Mail(), TestContext.Current.CancellationToken));
        Assert.Contains("login.microsoftonline.com", offline.Message);

        // HttpClient meldet eine Zeitüberschreitung als Abbruch – ohne dass jemand abgebrochen hätte.
        using var slow = new FakeMicrosoft { Failure = new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout.", new TimeoutException()) };
        var late = await Assert.ThrowsAsync<MailSendException>(() => slow.Sender().SendAsync(Settings, Mail(), TestContext.Current.CancellationToken));
        Assert.Contains("Zeitüberschreitung", late.Message);
    }

    [Fact]
    public async Task Invalid_addresses_are_refused_before_anything_leaves_the_computer()
    {
        using var microsoft = new FakeMicrosoft();

        await Assert.ThrowsAsync<MailSendException>(() =>
            microsoft.Sender().SendAsync(Settings with { SenderEmail = "keine Adresse" }, Mail(), TestContext.Current.CancellationToken));

        Assert.Empty(microsoft.Requests);
    }

    [Fact]
    public async Task The_log_names_the_failure_but_neither_secret_nor_mailbox()
    {
        using var microsoft = new FakeMicrosoft();
        microsoft.SendAnswer = (HttpStatusCode.Forbidden, """{"error":{"code":"ErrorAccessDenied","message":"Access is denied."}}""");
        var log = new ListLogger();

        await Assert.ThrowsAsync<MailSendException>(() => microsoft.Sender(log).SendAsync(Settings, Mail(), TestContext.Current.CancellationToken));

        var line = Assert.Single(log.Lines);
        Assert.Contains("ErrorAccessDenied", line);
        Assert.DoesNotContain(Secret, line);
        Assert.DoesNotContain("muster.example", line);
        Assert.DoesNotContain("kunde.example", line);
    }

    private sealed class ListLogger : ILogger<Microsoft365MailSender>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }
}

/// <summary>Stellt Anmeldung und Mailversand von Microsoft nach und merkt sich, was ankam.</summary>
internal sealed class FakeMicrosoft : HttpMessageHandler
{
    public sealed record Request(string Line, string? ContentType, string? Authorization, string Body);

    public List<Request> Requests { get; } = [];
    public Exception? Failure { get; init; }
    public (HttpStatusCode Status, string Body) TokenAnswer { get; set; } = (HttpStatusCode.OK, """{"token_type":"Bearer","expires_in":3599,"access_token":"zugang-1"}""");
    public (HttpStatusCode Status, string Body) SendAnswer { get; set; } = (HttpStatusCode.Accepted, "");

    public Microsoft365MailSender Sender(ILogger<Microsoft365MailSender>? logger = null) =>
        new(new HttpClient(this, disposeHandler: false), logger ?? NullLogger<Microsoft365MailSender>.Instance);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new Request($"{request.Method} {request.RequestUri!.AbsoluteUri}", request.Content?.Headers.ContentType?.ToString(),
            request.Headers.Authorization?.ToString(), body));
        var (status, text) = request.RequestUri.Host == "login.microsoftonline.com" ? TokenAnswer : SendAnswer;
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(text, Encoding.UTF8, new MediaTypeHeaderValue("application/json")),
        };
    }
}
