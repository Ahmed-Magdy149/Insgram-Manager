using System.Threading.Channels;

namespace Insgram_Manager.Interfaces.Authentication;

public enum LoginProvider
{
    Instagram,
    Facebook
}

public sealed record LoginRequest(LoginProvider Provider, string Username, string Password, bool RememberSession, bool ShowWindow = false);

/// <summary>One box, choice or button of the hidden page. The id finds the same element again when the user answers.</summary>
public sealed record LoginControl(int Id, string Label, string Type = "text", bool IsOn = false, bool IsPrimary = false);

/// <summary>
/// What Instagram or Facebook shows on a step that needs the user. The app draws the same step with its own controls,
/// in whatever language the site uses.
/// </summary>
public sealed record LoginScreen
{
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<string> Lines { get; init; } = [];
    public IReadOnlyList<LoginControl> Fields { get; init; } = [];
    public IReadOnlyList<LoginControl> Choices { get; init; } = [];
    public IReadOnlyList<LoginControl> Checks { get; init; } = [];
    public IReadOnlyList<LoginControl> Buttons { get; init; } = [];

    /// <summary>A puzzle inside a frame cannot be drawn with the app's own controls.</summary>
    public bool HasPuzzle { get; init; }

    /// <summary>The letters to copy, as a picture.</summary>
    public string? Captcha { get; init; }

    /// <summary>The whole page as a picture. A click on it lands on the same spot of the page.</summary>
    public string? Picture { get; init; }

    public bool CanBeDrawn => !HasPuzzle && (Fields.Count > 0 || Choices.Count > 0 || Buttons.Count > 0);
}

/// <summary>What the user did: pressed a button with the filled boxes, picked a choice, or used the picture of the page.</summary>
public abstract record LoginInput
{
    public sealed record Press(int? ButtonId, IReadOnlyDictionary<int, string> Answers) : LoginInput;

    public sealed record Pick(int ControlId) : LoginInput;

    public sealed record Click(double X, double Y) : LoginInput;

    public sealed record Type(string Text) : LoginInput;
}

/// <summary>
/// Connects one login attempt in the hidden browser with the login page of the app.
/// The browser side reports what it is doing, and the user answers here when a step needs a person.
/// </summary>
public sealed class LoginAssistant
{
    private readonly Channel<LoginInput> _inputs = Channel.CreateUnbounded<LoginInput>();

    public event Action? Changed;

    public string Step { get; private set; } = string.Empty;

    /// <summary>The step that needs the user, or null while the app goes on by itself.</summary>
    public LoginScreen? Screen { get; private set; }

    /// <summary>The last answer is on its way and the page did not react yet.</summary>
    public bool IsSending { get; private set; }

    /// <summary>Set by the user, for a page that the app does not draw well.</summary>
    public bool WantsPicture { get; set; }

    public void Report(string step)
    {
        Step = step;
        Screen = null;
        IsSending = false;
        Changed?.Invoke();
    }

    public void Show(LoginScreen screen)
    {
        Screen = screen;
        IsSending = false;
        Changed?.Invoke();
    }

    public void Send(LoginInput input)
    {
        IsSending = input is LoginInput.Press;
        _inputs.Writer.TryWrite(input);
    }

    public bool TryGetInput(out LoginInput input) => _inputs.Reader.TryRead(out input!);
}
