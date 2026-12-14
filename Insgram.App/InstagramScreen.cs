namespace InsgramApp;

public enum FollowState { Unknown, Following, Requested, NotFollowing }

/// <summary>One thing on the screen of the Instagram app. The label is what a person reads on it.</summary>
public sealed record ScreenItem(string Id, string Text, string Description, bool IsButton, int Top, Func<bool> Press)
{
    public string Label => Text.Length > 0 ? Text : Description;
}

/// <summary>
/// Understands the screens of the Instagram app, in English and Arabic.
/// Only exact words count, so a button that says something else is never pressed.
/// </summary>
public static class InstagramScreen
{
    private static readonly string[] Following = ["Following", "أتابع", "أتابعه", "أتابعها", "تتابعه", "متابَع", "متابع"];
    private static readonly string[] Requested = ["Requested", "تم الطلب", "تم إرسال الطلب", "تم إرسال طلب", "مطلوب"];
    private static readonly string[] Follow = ["Follow", "Follow back", "متابعة", "رد المتابعة", "متابعة أيضًا"];

    private static readonly string[] Confirm =
        ["Unfollow", "Cancel request", "Cancel follow request", "إلغاء المتابعة", "إلغاء الطلب", "إلغاء طلب المتابعة"];

    private static readonly string[] Unavailable =
        ["User not found", "page isn't available", "page isn’t available", "profile isn't available", "profile isn’t available", "المستخدم غير موجود", "الصفحة غير متاحة", "الصفحة غير متوفرة", "الملف الشخصي غير متاح", "الملف الشخصي غير متوفر"];

    private static readonly string[] Blocked =
        ["Try again later", "Action blocked", "We restrict certain activity", "We limit how often", "إعادة المحاولة لاحق", "حاول مرة أخرى لاحق", "تم حظر الإجراء"];

    private static readonly string[] Verify = ["Confirm it's you", "Confirm it’s you", "Help us confirm", "suspended your account"];

    // The page of the new file says this until it is ready.
    private static readonly string[] Preparing = ["preparing your information", "تجهيز معلوماتك"];

    private static readonly string[] LoggedOut = ["Create new account", "إنشاء حساب جديد"];

    /// <summary>Why the job must not go on, or null.</summary>
    public static string? FindStop(IReadOnlyList<ScreenItem> items)
    {
        if (Contains(items, Blocked))
            return "Instagram temporarily blocked this action. Wait at least a day before resuming.";
        if (Contains(items, Verify))
            return "Instagram asks you to verify your account. Complete it yourself, then resume.";

        return Contains(items, LoggedOut) ? "Log in inside the Instagram app first, then resume." : null;
    }

    /// <summary>Instagram shows a file that it still prepares.</summary>
    public static bool IsExportPreparing(IReadOnlyList<ScreenItem> items) => Contains(items, Preparing);

    /// <summary>The right person is on the screen with a follow button, or Instagram says that there is nobody.</summary>
    public static bool IsProfileReady(IReadOnlyList<ScreenItem> items, string username) =>
        FindFollowButton(items) is null
            ? Contains(items, Unavailable)
            : items.Any(i => i.Label.Equals(username, StringComparison.OrdinalIgnoreCase));

    /// <summary>The button of the profile itself. People under "Suggested for you" have their own buttons further down.</summary>
    public static ScreenItem? FindFollowButton(IReadOnlyList<ScreenItem> items) =>
        // The box around this button has a similar name and no text, so the name must match completely.
        items.FirstOrDefault(i => i.Id == "profile_header_follow_button")
        ?? items
            .Where(i => i.IsButton && GetState(i) != FollowState.Unknown && !i.Id.StartsWith("row_", StringComparison.Ordinal) &&
                        !i.Id.Contains("suggest", StringComparison.Ordinal) && !i.Id.Contains("recommend", StringComparison.Ordinal))
            .MinBy(i => i.Top);

    public static FollowState GetState(ScreenItem button) =>
        Is(button, Following) ? FollowState.Following
        : Is(button, Requested) ? FollowState.Requested
        : Is(button, Follow) ? FollowState.NotFollowing
        : FollowState.Unknown;

    /// <summary>"Unfollow" or "Cancel request" in the list or the window that opens after the button. Never a plain "Cancel".</summary>
    public static ScreenItem? FindConfirm(IReadOnlyList<ScreenItem> items) =>
        items.FirstOrDefault(i => i.Id == "follow_sheet_unfollow_row") ?? items.FirstOrDefault(i => Is(i, Confirm));

    private static bool Is(ScreenItem item, string[] words) =>
        words.Any(w => item.Label.Equals(w, StringComparison.OrdinalIgnoreCase));

    // Long texts are posts and bios, which can say anything.
    private static bool Contains(IReadOnlyList<ScreenItem> items, string[] words) =>
        items.Any(i => i.Label.Length < 200 && words.Any(w => i.Label.Contains(w, StringComparison.OrdinalIgnoreCase)));
}
