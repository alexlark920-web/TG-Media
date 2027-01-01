using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TExplorer;

// Leaving the account: ends the session in Telegram, unlike deleting the data of this PC.
public sealed partial class MainWindow
{
    private bool _isSigningOut;

    private FrameworkElement BuildSignOutButton(TextBlock result)
    {
        var button = new Button { Content = Tr("Выйти из аккаунта…"), Padding = new Thickness(14, 8, 14, 8), IsEnabled = !_isSigningOut };
        button.Click += async (_, _) => await SignOutAsync(button, result);
        return button;
    }

    private async Task SignOutAsync(Button button, TextBlock result)
    {
        if (_isSigningOut || _telegramService is not { IsReady: true } service)
            return;
        if (service.IsOffline)
        {
            result.Text = Tr("Нет связи с Telegram. Выйти можно, когда она появится.");
            return;
        }

        var text = Tr("Сеанс исчезнет из списка устройств Telegram, скачанные файлы, в том числе для доступа без интернета, удалятся с этого компьютера. ") +
                   Tr("Чаты и файлы в Telegram останутся. Чтобы войти снова, понадобится номер телефона или QR-код.") +
                   (_transfers.ActiveCount > 0 ? Tr($" Незавершённые передачи остановятся: {_transfers.ActiveCount}.") : "");
        if (!await AskAsync(Tr("Выйти из аккаунта?"), new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, Tr("Выйти"), dangerous: true) ||
            _isSigningOut || !ReferenceEquals(service, _telegramService))
            return;

        _isSigningOut = true;
        button.IsEnabled = false;
        result.Text = Tr("Выходим из аккаунта…");
        try
        {
            await _transfers.CancelAllAsync(TimeSpan.FromSeconds(5));
            var outcome = await service.SignOutAsync();
            if (_isClosing || !ReferenceEquals(service, _telegramService))
                return;
            if (outcome == SignOutResult.Refused)
            {
                result.Text = Tr("Telegram не принял выход. Вы всё ещё в аккаунте, попробуйте позже.");
                return;
            }

            await ForgetSessionAsync();
            ForgetRadio();
            SavedPlayback.Forget(PlaybackPath);
            Loudness.Forget();
            _areAdsHidden = false; // That was a choice of the account.
            ForgetMyAudio();
            var message = Tr("Вы вышли из аккаунта.");
            if (outcome == SignOutResult.Done)
            {
                CleanOutbox();
                if (!await Task.Run(_vm.DeleteTelegramFiles))
                    message += Tr(" Часть скачанных файлов занята другой программой и осталась на диске.");
            }
            else
            {
                // The database stays: with it TDLib can finish signing out after a restart.
                message = Tr("Telegram не подтвердил выход. Проверьте список устройств в Telegram и завершите сеанс там, если он остался.");
            }
            _offline.Load();
            _isSigningOut = false;
            ReconnectAfterSignOut();
            ShowSettings();
            _settingsResult!.Text = message;
        }
        finally
        {
            _isSigningOut = false;
            button.IsEnabled = true;
        }
    }

    // Shows the sign-in form again. The app keys are still saved.
    private void ReconnectAfterSignOut()
    {
#if DEBUG
        if (DemoTdClient.IsRequested)
        {
            StartTelegramService(new TelegramCredentials(1, "demo"), null, new DemoTdClient(_vm.DataDirectory, signedOut: true));
            return;
        }
#endif
        TelegramCredentials? credentials = null;
        try { credentials = _vm.ReadCredentials(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException) { }
        if (credentials is not null)
            StartTelegramService(credentials, null);
    }

    /// <summary>Closes the connection and empties everything on the screen that belongs to the account.</summary>
    private async Task ForgetSessionAsync()
    {
        _workspaceCts?.Cancel();
        DisposeActiveMedia();
        await _transfers.CancelAllAsync(TimeSpan.FromSeconds(5));
        if (_telegramService is not null)
        {
            UnsubscribeTelegramEvents(_telegramService);
            await _telegramService.DisposeAsync();
            _telegramService = null;
        }
        SetSignInStep(null, isQr: false);
        _sourceTree = null;
        _loadedItems.Clear();
        _selectedItems.Clear();
        _miniThumbCache.Clear();
        _thumbFilePathCache.Clear();
        _rowAvatars.Clear();
        ForgetTags();
        ForgetNews();
        _forumTopicsCache.Clear();
        _chatList = null; // A folder of that account.
        _expandedForumChatIds.Clear();
        _pendingPostLoginNavigate = false;
        _history.Reset(new NavLocation(NavKind.Settings));
        UpdateNavigationBar();
        RenderSourceTree();
        _authActions?.Children.Clear();
        if (_authErrorText is not null) _authErrorText.Text = string.Empty;
        ResetQrUiState();
        ForgetOffline();
    }
}
