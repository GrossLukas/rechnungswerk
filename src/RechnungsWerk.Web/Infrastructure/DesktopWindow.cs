using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace RechnungsWerk.Web.Infrastructure;

/// <summary>Ein Knopf im Fenster des Windows-Programms.</summary>
/// <param name="Id">Nummer, mit der <see cref="WindowText.OnClick"/> ihn meldet; ab 100, darunter liegen die von Windows.</param>
/// <param name="Text">Beschriftung.</param>
internal sealed record WindowButton(int Id, string Text);

/// <summary>Inhalt und Verhalten eines Fensters.</summary>
internal sealed record WindowText(string Heading, string Content)
{
    public string? Footer { get; init; }

    public IReadOnlyList<WindowButton> Buttons { get; init; } = [];

    /// <summary>Läuft im Hintergrund weiter: lässt sich in die Taskleiste legen und zeigt keinen Fortschritt an.</summary>
    public bool CanMinimize { get; init; }

    public bool StartMinimized { get; init; }

    /// <summary>Laufender Balken ohne Prozentangabe – für etwas, das eine Weile dauert.</summary>
    public bool Busy { get; init; }

    /// <summary>Wird bei jedem Knopf aufgerufen (2 = Fenster geschlossen). Ergebnis: Soll das Fenster zugehen?</summary>
    public Func<int, bool>? OnClick { get; init; }

    /// <summary>Verweis im Text (<c>&lt;a href="…"&gt;</c>) angeklickt.</summary>
    public Action<string>? OnLink { get; init; }

    /// <summary>Windows wird heruntergefahren oder das Konto abgemeldet; kehrt erst zurück, wenn alles gespeichert ist.</summary>
    public Action? OnSessionEnd { get; init; }
}

/// <summary>
/// Die Fenster des Windows-Programms: das kleine Fenster, solange RechnungsWerk läuft, und die Meldungen davor. Windows
/// zeichnet sie selbst (TaskDialog) – mit dem Zeichen von RechnungsWerk, in der am Rechner eingestellten Schrift und Größe
/// und für Screenreader lesbar. Eine eigene Oberflächenbibliothek bräuchte dafür ein Vielfaches des Platzes.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DesktopWindow : IDisposable
{
    public const string Title = "RechnungsWerk";
    public const int Closed = 2;

    private readonly WindowText text;
    private readonly TaskDialogCallback callback;
    private readonly SubclassProcedure sessionEnd;
    private readonly ManualResetEventSlim created = new();
    private Thread? thread;
    private Exception? failure;
    private IntPtr window;
    private bool closing;
    private volatile bool sessionEnding;

    private DesktopWindow(WindowText text)
    {
        this.text = text;
        // Beide Rückrufe ruft Windows auf: Als Felder gehalten, damit sie nicht vorher weggeräumt werden.
        callback = OnNotification;
        sessionEnd = OnWindowMessage;
    }

    /// <summary>Zeigt das Fenster und wartet, bis es zugeht.</summary>
    /// <returns>Nummer des Knopfs, mit dem es geschlossen wurde.</returns>
    public static int Show(WindowText text)
    {
        // Eigener Thread im Modell, das Windows für Fenster verlangt; der Hauptthread der Anwendung hat ein anderes.
        var result = Closed;
        var dialog = new DesktopWindow(text);
        dialog.Start(() => result = dialog.Run());
        dialog.thread!.Join();
        return dialog.failure is { } failure ? throw new InvalidOperationException("Das Fenster ließ sich nicht öffnen.", failure) : result;
    }

    /// <summary>Öffnet das Fenster neben der Arbeit; <see cref="Dispose"/> schließt es.</summary>
    public static DesktopWindow Open(WindowText text)
    {
        var dialog = new DesktopWindow(text);
        dialog.Start(() => dialog.Run());
        return dialog;
    }

    public void Dispose()
    {
        // Erst schließen, wenn es offen ist – sonst ginge die Bitte ins Leere und das Fenster bliebe stehen.
        if (thread is { IsAlive: true } && created.Wait(TimeSpan.FromSeconds(3)) && window != 0)
        {
            closing = true;
            PostMessage(window, ClickButton, Closed, 0);
            // Beim Herunterfahren wartet das Fenster selbst auf das Aufräumen – dann nicht umgekehrt auch noch auf das Fenster.
            if (!sessionEnding && Environment.CurrentManagedThreadId != thread.ManagedThreadId)
            {
                thread.Join(TimeSpan.FromSeconds(2));
            }
        }
    }

    private void Start(Action run)
    {
        thread = new Thread(() =>
        {
            try
            {
                run();
            }
            catch (Exception ex)
            {
                // Ein Fehler hier beendete sonst den ganzen Prozess – dabei fehlt nur das Fenster.
                failure = ex;
            }
            finally
            {
                created.Set();
            }
        })
        {
            IsBackground = true,
            Name = "Fenster",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private int Run()
    {
        var strings = new List<IntPtr>();
        IntPtr Native(string? value)
        {
            if (value is null)
            {
                return 0;
            }

            var pointer = Marshal.StringToHGlobalUni(value);
            strings.Add(pointer);
            return pointer;
        }

        var buttons = text.Buttons.Count > 0 ? text.Buttons : [new WindowButton(Closed, "Schließen")];
        var buttonSize = Marshal.SizeOf<TaskDialogButton>();
        var buttonArray = Marshal.AllocHGlobal(buttonSize * buttons.Count);
        var logo = LoadLogo(48);
        try
        {
            for (var i = 0; i < buttons.Count; i++)
            {
                Marshal.StructureToPtr(new TaskDialogButton { Id = buttons[i].Id, Text = Native(buttons[i].Text) }, buttonArray + (i * buttonSize), fDeleteOld: false);
            }

            var config = new TaskDialogConfig
            {
                Size = (uint)Marshal.SizeOf<TaskDialogConfig>(),
                Flags = EnableHyperlinks | AllowCancellation | SizeToContent | (logo != 0 ? UseIconHandle : 0)
                        | (text.CanMinimize ? CanBeMinimized : 0) | (text.Busy ? MarqueeProgressBar : 0),
                WindowTitle = Native(Title),
                MainIcon = logo,
                MainInstruction = Native(text.Heading),
                Content = Native(text.Content),
                ButtonCount = (uint)buttons.Count,
                Buttons = buttonArray,
                DefaultButton = buttons[0].Id,
                Footer = Native(text.Footer),
                Callback = Marshal.GetFunctionPointerForDelegate(callback),
            };
            var result = TaskDialogIndirect(ref config, out var pressed, 0, 0);
            return result == 0 ? pressed : throw new InvalidOperationException($"Das Fenster ließ sich nicht öffnen (0x{result:x8}).");
        }
        finally
        {
            strings.ForEach(Marshal.FreeHGlobal);
            Marshal.FreeHGlobal(buttonArray);
            if (logo != 0)
            {
                DestroyIcon(logo);
            }
        }
    }

    private int OnNotification(IntPtr handle, uint notification, IntPtr wParam, IntPtr lParam, IntPtr reference)
    {
        switch (notification)
        {
            case NotificationCreated:
                window = handle;
                SendMessage(handle, SetIcon, 0, LoadLogo(16));
                SendMessage(handle, SetIcon, 1, LoadLogo(32));
                if (text.OnSessionEnd is not null)
                {
                    SetWindowSubclass(handle, sessionEnd, 1, 0);
                }

                if (text.Busy)
                {
                    SendMessage(handle, SetMarquee, 1, 0);
                    foreach (var button in text.Buttons)
                    {
                        SendMessage(handle, EnableButton, button.Id, 0);
                    }
                }

                if (text.StartMinimized)
                {
                    ShowWindow(handle, Minimize);
                }

                created.Set();
                return Close;

            case NotificationButton:
                if (closing)
                {
                    return Close;
                }

                // Esc schlösse das Fenster wie das Kreuz – ein Versehen soll RechnungsWerk nicht beenden.
                if ((text.CanMinimize || text.Busy) && wParam == Closed && (GetKeyState(Escape) & 0x8000) != 0)
                {
                    return KeepOpen;
                }

                return text.OnClick is null ? (text.Busy ? KeepOpen : Close) : text.OnClick((int)wParam) ? Close : KeepOpen;

            case NotificationLink:
                text.OnLink?.Invoke(Marshal.PtrToStringUni(lParam) ?? "");
                return Close;

            default:
                return Close;
        }
    }

    /// <summary>Wartet beim Herunterfahren von Windows, bis die Anwendung aufgeräumt hat – danach ist der Prozess weg.</summary>
    private IntPtr OnWindowMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr reference)
    {
        if (message == EndSession && wParam != 0)
        {
            sessionEnding = true;
            text.OnSessionEnd?.Invoke();
            return 0;
        }

        return DefSubclassProc(handle, message, wParam, lParam);
    }

    /// <summary>Zeichen von RechnungsWerk aus der Programmdatei, passend zur Bildschirmskalierung.</summary>
    private static IntPtr LoadLogo(int size)
    {
        var scaled = size * (int)GetDpiForSystem() / 96;
        return Environment.ProcessPath is { } program && PrivateExtractIcons(program, 0, scaled, scaled, out var icon, 0, 1, 0) == 1 ? icon : 0;
    }

    /// <summary>Legt Text in die Zwischenablage.</summary>
    public static bool Copy(string value)
    {
        const uint movable = 0x0002;
        const uint unicodeText = 13;
        if (!OpenClipboard(0))
        {
            return false;
        }

        try
        {
            var bytes = (value.Length + 1) * 2;
            var memory = GlobalAlloc(movable, (nuint)bytes);
            var target = memory == 0 ? 0 : GlobalLock(memory);
            if (target == 0)
            {
                return false;
            }

            Marshal.Copy((value + '\0').ToCharArray(), 0, target, value.Length + 1);
            GlobalUnlock(memory);
            EmptyClipboard();
            // Ab hier gehört der Speicher Windows.
            return SetClipboardData(unicodeText, memory) != 0;
        }
        finally
        {
            CloseClipboard();
        }
    }

    // ------------------------------------------------------------------ Windows

    private const uint EnableHyperlinks = 0x0001;
    private const uint UseIconHandle = 0x0002;
    private const uint AllowCancellation = 0x0008;
    private const uint MarqueeProgressBar = 0x0400;
    private const uint CanBeMinimized = 0x8000;
    private const uint SizeToContent = 0x01000000;

    private const uint NotificationCreated = 0;
    private const uint NotificationButton = 2;
    private const uint NotificationLink = 3;
    private const int Close = 0;
    private const int KeepOpen = 1;

    private const uint EndSession = 0x0016;
    private const uint SetIcon = 0x0080;
    private const uint ClickButton = 0x0400 + 102;
    private const uint SetMarquee = 0x0400 + 107;
    private const uint EnableButton = 0x0400 + 111;
    private const int Minimize = 6;
    private const int Escape = 0x1B;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int TaskDialogCallback(IntPtr handle, uint notification, IntPtr wParam, IntPtr lParam, IntPtr reference);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr SubclassProcedure(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr reference);

    // Windows legt diese beiden Strukturen lückenlos ab – ohne Pack stünden die Zeiger an der falschen Stelle.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TaskDialogConfig
    {
        public uint Size;
        public IntPtr Parent;
        public IntPtr Instance;
        public uint Flags;
        public uint CommonButtons;
        public IntPtr WindowTitle;
        public IntPtr MainIcon;
        public IntPtr MainInstruction;
        public IntPtr Content;
        public uint ButtonCount;
        public IntPtr Buttons;
        public int DefaultButton;
        public uint RadioButtonCount;
        public IntPtr RadioButtons;
        public int DefaultRadioButton;
        public IntPtr VerificationText;
        public IntPtr ExpandedInformation;
        public IntPtr ExpandedControlText;
        public IntPtr CollapsedControlText;
        public IntPtr FooterIcon;
        public IntPtr Footer;
        public IntPtr Callback;
        public IntPtr CallbackData;
        public uint Width;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TaskDialogButton
    {
        public int Id;
        public IntPtr Text;
    }

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern int TaskDialogIndirect(ref TaskDialogConfig config, out int button, IntPtr radioButton, IntPtr verification);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool SetWindowSubclass(IntPtr handle, SubclassProcedure procedure, IntPtr id, IntPtr reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern IntPtr DefSubclassProc(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern IntPtr SendMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
    private static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int width, int height, out IntPtr icon, IntPtr id, uint count, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ShowWindow(IntPtr handle, int command);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetKeyState(int key);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool OpenClipboard(IntPtr owner);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool CloseClipboard();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GlobalAlloc(uint flags, nuint bytes);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GlobalUnlock(IntPtr memory);
}
