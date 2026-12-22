using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using RechnungsWerk.Web.Components.Pages.Archive;
using RechnungsWerk.Web.Components.Pages.Business;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Tests.Web;

/// <summary>
/// Die Seiten mit Firmendaten laufen als Live-Komponenten. Der Server prüft die Anmeldung nur beim Abruf – in der
/// Verbindung danach (auch einer fortgesetzten) muss die Seite selbst prüfen, bevor sie etwas lädt, zeichnet oder ausführt.
/// </summary>
public sealed class PageAccessTests
{
    private static ClaimsPrincipal User(UserRole role, bool mustChangePassword = false)
    {
        var identity = new ClaimsIdentity("Test", ClaimTypes.Name, ClaimTypes.Role);
        identity.AddClaim(new Claim(ClaimTypes.Name, "person@example.org"));
        identity.AddClaim(new Claim(ClaimTypes.Role, role.ToString()));
        if (mustChangePassword)
        {
            identity.AddClaim(new Claim(AppRoles.MustChangePasswordClaim, "1"));
        }

        return new ClaimsPrincipal(identity);
    }

    private static readonly ClaimsPrincipal Anonymous = new(new ClaimsIdentity());

    [Fact]
    public async Task A_page_follows_its_own_rules_in_the_connection_too()
    {
        using var services = Services(Anonymous);
        var authorization = services.GetRequiredService<IAuthorizationService>();
        var policies = services.GetRequiredService<IAuthorizationPolicyProvider>();
        Task<bool> Allowed(Type page, ClaimsPrincipal user) => PageAccess.IsAllowedAsync(page, user, authorization, policies);

        // Das Archiv sehen alle Angemeldeten, Rechnungen nur Buchhaltung und Administrator, Benutzer nur der Administrator.
        Assert.True(await Allowed(typeof(ArchiveList), User(UserRole.Reader)));
        Assert.False(await Allowed(typeof(InvoiceList), User(UserRole.Reader)));
        Assert.True(await Allowed(typeof(InvoiceList), User(UserRole.Accountant)));
        Assert.False(await Allowed(typeof(UserList), User(UserRole.Accountant)));
        Assert.True(await Allowed(typeof(UserList), User(UserRole.Admin)));
        Assert.False(await Allowed(typeof(ArchiveImportPage), User(UserRole.Accountant)));

        // Ohne Anmeldung nichts – und mit dem Einmal-Passwort nur die Seite „Konto“, die nicht live läuft.
        Assert.False(await Allowed(typeof(ArchiveList), Anonymous));
        Assert.False(await Allowed(typeof(ArchiveList), User(UserRole.Admin, mustChangePassword: true)));
    }

    [Fact]
    public void Every_live_page_with_company_data_checks_itself()
    {
        // Eine neue Seite, die nicht von SignedInPage erbt, liefe in einer fortgesetzten Verbindung ohne jede Prüfung.
        var pages = typeof(SignedInPage).Assembly.GetTypes()
            .Where(t => t.Namespace is "RechnungsWerk.Web.Components.Pages.Archive" or "RechnungsWerk.Web.Components.Pages.Business")
            .Where(t => t.GetCustomAttributes(typeof(RouteAttribute), inherit: false).Length > 0)
            .ToList();

        Assert.True(pages.Count >= 15);
        Assert.All(pages, page => Assert.True(typeof(SignedInPage).IsAssignableFrom(page), page.Name));
        Assert.All(pages, page => Assert.NotEmpty(page.GetCustomAttributes(inherit: true).OfType<IAuthorizeData>()));
    }

    [Fact]
    public async Task An_allowed_account_gets_the_page()
    {
        using var services = Services(User(UserRole.Admin));
        using var renderer = new TestRenderer(services);

        var page = await renderer.RenderAsync<ProbePage>();

        Assert.Equal(1, page.Loaded);
        Assert.True(renderer.Drawn);
        Assert.Empty(services.GetRequiredService<FakeNavigation>().Reloads);
        await renderer.ClickAsync();
        Assert.Equal(1, page.Clicks);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(UserRole.Accountant, false)]
    [InlineData(UserRole.Admin, true)]
    public async Task Without_the_right_a_resumed_connection_loads_and_draws_nothing(UserRole? role, bool mustChangePassword)
    {
        // So entsteht die Seite neu, wenn der Browser eine unterbrochene Verbindung fortsetzt: ohne Abruf beim Server.
        using var services = Services(role is { } known ? User(known, mustChangePassword) : Anonymous);
        using var renderer = new TestRenderer(services);

        var page = await renderer.RenderAsync<ProbePage>();

        Assert.Equal(0, page.Loaded);
        Assert.False(renderer.Drawn);
        // Der Browser lädt neu – dort entscheidet wieder der Server, wohin es geht.
        Assert.Single(services.GetRequiredService<FakeNavigation>().Reloads);
    }

    [Fact]
    public async Task When_the_sign_in_ends_the_page_takes_no_more_actions_even_if_the_browser_does_not_reload()
    {
        using var services = Services(User(UserRole.Admin));
        using var renderer = new TestRenderer(services);
        var page = await renderer.RenderAsync<ProbePage>();
        await renderer.ClickAsync();
        Assert.Equal(1, page.Clicks);

        // Konto deaktiviert, abgemeldet oder herabgestuft: Die Verbindung erfährt es über den Anmeldezustand.
        await renderer.Dispatcher.InvokeAsync(() => services.GetRequiredService<FakeAuthentication>().Set(User(UserRole.Accountant)));
        await renderer.Dispatcher.InvokeAsync(() => { });

        Assert.Single(services.GetRequiredService<FakeNavigation>().Reloads);
        var batches = renderer.Batches;
        await renderer.ClickAsync();
        Assert.Equal(1, page.Clicks);
        // Auch eine laufende Anzeige zeichnet nichts mehr nach.
        await renderer.Dispatcher.InvokeAsync(page.Refresh);
        Assert.Equal(batches, renderer.Batches);
    }

    [Fact]
    public void Nobody_has_no_rights_at_all()
    {
        Assert.False(Actor.Nobody.IsSignedIn);
        Assert.False(Actor.Nobody.CanWrite);
        Assert.False(Actor.Nobody.IsAdmin);
        // Selbst mit der höchsten Rolle darf ein Konto ohne Namen nichts – so sieht eine gefälschte oder leere Anmeldung aus.
        Assert.False(new Actor("", UserRole.Admin).IsAdmin);
        Assert.False(new Actor("", UserRole.Admin).CanWrite);
        Assert.Null(Actor.From(Anonymous));
    }

    private static ServiceProvider Services(ClaimsPrincipal user)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorizationCore();
        services.AddSingleton(new FakeAuthentication(user));
        services.AddSingleton<AuthenticationStateProvider>(sp => sp.GetRequiredService<FakeAuthentication>());
        services.AddSingleton<FakeNavigation>();
        services.AddSingleton<NavigationManager>(sp => sp.GetRequiredService<FakeNavigation>());
        services.AddSingleton<IJSRuntime, FakeJs>();
        return services.BuildServiceProvider();
    }

    /// <summary>Eine Seite nur für den Administrator, die zählt, was mit ihr geschieht.</summary>
    [Authorize(Roles = AppRoles.Admin)]
    private sealed class ProbePage : SignedInPage
    {
        public int Loaded { get; private set; }

        public int Clicks { get; private set; }

        public void Refresh() => StateHasChanged();

        protected override void OnInitialized() => Loaded++;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "button");
            builder.AddAttribute(1, "onclick", EventCallback.Factory.Create(this, () => Clicks++));
            builder.AddContent(2, "Speichern");
            builder.CloseElement();
        }
    }

    private sealed class FakeAuthentication(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        private ClaimsPrincipal current = user;

        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(current));

        public void Set(ClaimsPrincipal next)
        {
            current = next;
            NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
        }
    }

    private sealed class FakeNavigation : NavigationManager
    {
        public FakeNavigation() => Initialize("http://localhost/", "http://localhost/einstellungen/benutzer");

        public List<string> Reloads { get; } = [];

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            if (options.ForceLoad)
            {
                Reloads.Add(uri);
            }
        }
    }

    private sealed class FakeJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            ValueTask.FromResult(default(TValue)!);
    }

#pragma warning disable BL0006 // Die Typen des Zeichenbaums sind für Renderer gedacht – dieser hier ist einer.
    /// <summary>Kleinster Renderer, der sich wie eine Live-Verbindung ausgibt und festhält, was gezeichnet wurde.</summary>
    private sealed class TestRenderer(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        private ulong clickHandler;

        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        public bool Drawn { get; private set; }

        public int Batches { get; private set; }

        protected override RendererInfo RendererInfo { get; } = new("Test", isInteractive: true);

        public async Task<T> RenderAsync<T>()
            where T : IComponent
        {
            var component = (T)InstantiateComponent(typeof(T));
            await Dispatcher.InvokeAsync(() => RenderRootComponentAsync(AssignRootComponentId(component)));
            return component;
        }

        public Task ClickAsync() => Dispatcher.InvokeAsync(() => DispatchEventAsync(clickHandler, null, EventArgs.Empty));

        protected override void HandleException(Exception exception) =>
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception).Throw();

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch)
        {
            Batches++;
            var frames = renderBatch.ReferenceFrames;
            for (var i = 0; i < frames.Count; i++)
            {
                var frame = frames.Array[i];
                Drawn |= frame.FrameType == RenderTreeFrameType.Element;
                if (frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeEventHandlerId != 0)
                {
                    clickHandler = frame.AttributeEventHandlerId;
                }
            }

            return Task.CompletedTask;
        }
    }
#pragma warning restore BL0006
}
