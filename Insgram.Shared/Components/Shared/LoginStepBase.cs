using Insgram_Manager.Interfaces.Authentication;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Insgram_Manager.Components.Shared;

/// <summary>
/// Code-behind for one login step: the same title, boxes, choices and buttons that Instagram or Facebook shows,
/// drawn by the app. The picture of the page is used when a step cannot be drawn.
/// </summary>
public class LoginStepBase : ComponentBase
{
    private readonly Dictionary<int, string> _answers = [];

    [Parameter, EditorRequired]
    public LoginAssistant Assistant { get; set; } = default!;

    [Parameter, EditorRequired]
    public LoginProvider Provider { get; set; }

    /// <summary>The same page is also open in a normal browser window on the computer.</summary>
    [Parameter]
    public bool IsInWindow { get; set; }

    [Parameter]
    public EventCallback OnCancel { get; set; }

    [Parameter]
    public EventCallback OnOpenWindow { get; set; }

    protected string TypedText { get; set; } = string.Empty;

    protected LoginScreen? Screen => Assistant.Screen;

    protected bool ShowsPicture => Screen is { Picture: not null } && (Assistant.WantsPicture || !Screen.CanBeDrawn);

    /// <summary>Nothing to fill or choose, so the user acts somewhere else, such as a notification on the phone.</summary>
    protected bool IsWaitingElsewhere => Screen is { CanBeDrawn: true, Captcha: null } && Screen.Fields.Count == 0 && Screen.Choices.Count == 0;

    protected LoginControl? PrimaryButton => IsWaitingElsewhere ? null : Screen?.Buttons.FirstOrDefault(b => b.IsPrimary);

    protected string GetAnswer(LoginControl field) => _answers.GetValueOrDefault(field.Id, string.Empty);

    protected void SetAnswer(LoginControl field, ChangeEventArgs e) => _answers[field.Id] = e.Value?.ToString() ?? string.Empty;

    protected void Submit() => Press(PrimaryButton);

    protected void Press(LoginControl? button)
    {
        if (Screen is null || Assistant.IsSending)
            return;

        var answers = Screen.Fields
            .Select(f => (f.Id, Text: GetAnswer(f).Trim()))
            .Where(a => a.Text.Length > 0)
            .ToDictionary(a => a.Id, a => a.Text);

        // The forward button needs the answer. The others, such as "Get a new code", do not.
        if (button is null or { IsPrimary: true } && Screen.Fields.Count > 0 && answers.Count == 0)
            return;

        Assistant.Send(new LoginInput.Press(button?.Id, button is { IsPrimary: false } ? new Dictionary<int, string>() : answers));
        _answers.Clear();
    }

    protected void Pick(LoginControl control) => Assistant.Send(new LoginInput.Pick(control.Id));

    protected void ClickPicture(MouseEventArgs e) => Assistant.Send(new LoginInput.Click(e.OffsetX, e.OffsetY));

    protected void TypeText()
    {
        if (TypedText.Length == 0)
            return;

        Assistant.Send(new LoginInput.Type(TypedText));
        TypedText = string.Empty;
    }

    protected void TogglePicture() => Assistant.WantsPicture = !Assistant.WantsPicture;
}
