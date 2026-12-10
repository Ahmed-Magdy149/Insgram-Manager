namespace InsgramApp;

public sealed partial class MainPage
{
    private const string AddressKey = "Address";
    private const string UnreachableMessage =
        "The computer did not answer. Check that the app is open on it, that both use the same Wi-Fi, and that the address is right.";

    private const string HowToFindAddress =
        "On the computer, open the app, log in, and choose \"Use on my phone\" in the menu. Turn it on, then type here the numbers that it shows.";

    private readonly Entry _address = new()
    {
        Placeholder = "192.168.1.10", FontSize = 22, TextColor = Color.FromArgb("#211A29"), PlaceholderColor = Color.FromArgb("#A99DB6"),
        Keyboard = Keyboard.Url, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, ReturnType = ReturnType.Go
    };

    private partial async Task PrepareAsync()
    {
        if (!_form.Contains(_address))
        {
            _address.Completed += async (_, _) => await ConnectAsync();
            _form.Insert(2, _address);
        }

        _address.Text = Preferences.Get(AddressKey, string.Empty);
        if (_address.Text.Length > 0)
            await ConnectAsync();
        else
            ShowProblem(HowToFindAddress);
    }

    private partial Task ConnectAsync()
    {
        // People also type the whole link or the port.
        var typed = (_address.Text ?? string.Empty).Trim().Replace("https://", string.Empty).Replace("http://", string.Empty).Split('/', ':')[0];
        if (typed.Length == 0)
        {
            ShowProblem(HowToFindAddress);
            return Task.CompletedTask;
        }

        if (Uri.CheckHostName(typed) == UriHostNameType.Unknown)
        {
            ShowProblem("This is not an address. It looks like 192.168.1.10.");
            return Task.CompletedTask;
        }

        if (typed != Preferences.Get(AddressKey, string.Empty))
        {
            Preferences.Set(AddressKey, typed);
            TrustedComputerClient.Forget();
        }

        ShowBusy("Opening...");
        _pages.Source = $"https://{typed}:{TrustedComputerClient.Port}/?t={Environment.TickCount64}";
        return Task.CompletedTask;
    }
}
