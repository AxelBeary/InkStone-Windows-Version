using InkStone.App.Models;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace InkStone.App.Views;

internal sealed class GalleryVaultDialogs
{
    private readonly Window _owner;
    private readonly GalleryVault _vault;
    private readonly SemaphoreSlim _prompts = new(1, 1);
    private readonly CancellationTokenSource _ownerClosed = new();

    internal GalleryVaultDialogs(Window owner, GalleryVault vault)
    {
        _owner = owner;
        _vault = vault;
        _owner.Closed += (_, _) => _ownerClosed.Cancel();
    }

    internal Task<bool> EnsureConfiguredAsync(bool hasLockedProjects, CancellationToken cancellationToken = default) =>
        RunPromptAsync(token => EnsureConfiguredCoreAsync(hasLockedProjects, token), cancellationToken);

    internal Task<bool> UnlockAsync(string? reason = null, CancellationToken cancellationToken = default) =>
        RunPromptAsync(async token => await VerifyAsync(reason ?? "验证身份以访问锁定的作品。", token) is not null,
            cancellationToken);

    internal Task ManageAsync(bool hasLockedProjects, CancellationToken cancellationToken = default) =>
        RunPromptAsync(async token =>
        {
            if (_vault.GetStatus().State != GalleryVaultState.Ready)
                return await EnsureConfiguredCoreAsync(hasLockedProjects, token);

            if (await VerifyAsync("验证身份以管理作品保险箱。", token) is not GalleryVaultResult authorization)
                return false;

            return await ManageVerifiedAsync(authorization, token);
        }, cancellationToken);

    private async Task<bool> RunPromptAsync(Func<CancellationToken, Task<bool>> prompt, CancellationToken cancellationToken)
    {
        if (_ownerClosed.IsCancellationRequested || cancellationToken.IsCancellationRequested ||
            !_owner.DispatcherQueue.HasThreadAccess) return false;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _ownerClosed.Token);
        try
        {
            await _prompts.WaitAsync(lifetime.Token);
            try
            {
                return !lifetime.IsCancellationRequested && await prompt(lifetime.Token) && !lifetime.IsCancellationRequested;
            }
            finally
            {
                _prompts.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task<bool> EnsureConfiguredCoreAsync(bool hasLockedProjects, CancellationToken token)
    {
        switch (_vault.GetStatus().State)
        {
            case GalleryVaultState.Ready:
                return true;
            case GalleryVaultState.Unreadable:
                await ShowNoticeAsync("保险箱设置无法读取", "恢复原有保险箱设置后再试。锁定作品仍保持锁定。", token);
                return false;
        }

        bool helloAvailable = await _vault.IsHelloAvailableAsync();
        token.ThrowIfCancellationRequested();
        if (hasLockedProjects && !helloAvailable)
        {
            await ShowNoticeAsync("需要 Windows Hello", "作品库已有锁定的作品。请先在 Windows 中设置 Windows Hello，再验证身份并补设保险箱密码。", token);
            return false;
        }

        var allowHello = new CheckBox { Content = "允许使用 Windows Hello 解锁" };
        AutomationProperties.SetAutomationId(allowHello, "GalleryVaultEnableHello");
        string description = hasLockedProjects
            ? "已有锁定的作品。保存密码时需先通过 Windows Hello 验证此 Windows 帐户。"
            : "设置独立于 Windows 帐户的保险箱密码，用于访问锁定的作品。";

        return await ShowPasswordFormAsync("设置保险箱密码", "GalleryVaultSetupDialog", description,
            helloAvailable ? allowHello : null,
            password => _vault.InitializeAsync(password, allowHello.IsChecked == true, hasLockedProjects, OwnerHandle),
            token);
    }

    private async Task<GalleryVaultResult?> VerifyAsync(string reason, CancellationToken token)
    {
        var status = _vault.GetStatus();
        if (status.State != GalleryVaultState.Ready)
        {
            string message = status.State == GalleryVaultState.Missing
                ? "请打开保险箱设置，验证身份并补设保险箱密码。"
                : "恢复原有保险箱设置后再试。";
            await ShowNoticeAsync("无法验证保险箱", message, token);
            return null;
        }

        string? helloMessage = null;
        if (status.HelloEnabled)
        {
            bool available = await _vault.IsHelloAvailableAsync();
            token.ThrowIfCancellationRequested();
            if (available)
            {
                var result = await _vault.VerifyHelloAsync(OwnerHandle, reason);
                token.ThrowIfCancellationRequested();
                if (result.Succeeded) return result;
                helloMessage = HelloFallbackText(result.Outcome);
            }
            else
            {
                helloMessage = HelloFallbackText(GalleryVaultOutcome.Unavailable);
            }
        }

        var password = CreatePasswordBox("保险箱密码", "GalleryVaultPassword");
        var error = CreateErrorBar();
        var body = CreateBody(reason);
        body.Children.Add(password);
        if (helloMessage != null) ShowError(error, helloMessage);
        body.Children.Add(error);

        var dialog = CreateDialog("验证保险箱", "GalleryVaultUnlockDialog", body);
        dialog.PrimaryButtonText = "验证密码";
        dialog.DefaultButton = ContentDialogButton.Primary;
        if (status.HelloEnabled) dialog.SecondaryButtonText = "重试 Windows Hello";

        GalleryVaultResult? verified = null;
        ContentDialogResult decision;
        try
        {
            decision = await ShowDialogAsync(dialog, token, async () =>
            {
                string entered = password.Password;
                if (entered.Length == 0)
                {
                    ShowError(error, "请输入保险箱密码。");
                    password.Focus(FocusState.Programmatic);
                    return false;
                }

                password.Password = string.Empty;
                var result = await _vault.VerifyPasswordAsync(entered);
                if (result.Succeeded)
                {
                    verified = result;
                    return true;
                }

                if (!token.IsCancellationRequested)
                {
                    ShowError(error, ErrorText(result.Outcome));
                    password.Focus(FocusState.Programmatic);
                }
                return false;
            }, status.HelloEnabled ? async () =>
            {
                password.Password = string.Empty;
                var result = await _vault.VerifyHelloAsync(OwnerHandle, reason);
                if (result.Succeeded)
                {
                    verified = result;
                    return true;
                }

                if (!token.IsCancellationRequested)
                {
                    ShowError(error, HelloFallbackText(result.Outcome));
                    password.Focus(FocusState.Programmatic);
                }
                return false;
            } : null, error);
        }
        finally
        {
            password.Password = string.Empty;
        }

        return decision is ContentDialogResult.Primary or ContentDialogResult.Secondary ? verified : null;
    }

    private async Task<bool> ManageVerifiedAsync(GalleryVaultResult authorization, CancellationToken token)
    {
        var status = _vault.GetStatus();
        if (status.State != GalleryVaultState.Ready) return false;
        bool helloAvailable = await _vault.IsHelloAvailableAsync();
        token.ThrowIfCancellationRequested();

        var error = CreateErrorBar();
        var body = CreateBody(status.HelloEnabled ? "Windows Hello 解锁已启用。" : "Windows Hello 解锁未启用。");
        if (!helloAvailable) body.Children.Add(CreateText("Windows Hello 当前不可用。"));
        body.Children.Add(error);
        var dialog = CreateDialog("保险箱设置", "GalleryVaultManageDialog", body, "关闭");
        dialog.PrimaryButtonText = "更改密码";

        bool canToggle = status.HelloEnabled || helloAvailable;
        if (canToggle) dialog.SecondaryButtonText = status.HelloEnabled ? "关闭 Windows Hello" : "启用 Windows Hello";

        var decision = await ShowDialogAsync(dialog, token, secondary: canToggle ? async () =>
        {
            var result = await _vault.SetHelloEnabledAsync(!status.HelloEnabled, authorization, OwnerHandle);
            if (result.Succeeded) return true;
            if (!token.IsCancellationRequested) ShowError(error, ErrorText(result.Outcome));
            return false;
        } : null, error: error, commitsChanges: true);

        return decision switch
        {
            ContentDialogResult.Primary => await ShowPasswordFormAsync("更改保险箱密码", "GalleryVaultChangePasswordDialog",
                "更改后，访问锁定作品时请使用新密码。", null,
                password => _vault.ChangePasswordAsync(password, authorization), token),
            ContentDialogResult.Secondary => true,
            _ => false,
        };
    }

    private async Task<bool> ShowPasswordFormAsync(string title, string id, string description, CheckBox? allowHello,
        Func<string, Task<GalleryVaultResult>> save, CancellationToken token)
    {
        var password = CreatePasswordBox("新密码", "GalleryVaultPassword");
        var confirm = CreatePasswordBox("确认新密码", "GalleryVaultPasswordConfirmation");
        var error = CreateErrorBar();
        var body = CreateBody(description);
        body.Children.Add(password);
        body.Children.Add(confirm);
        if (allowHello != null) body.Children.Add(allowHello);
        body.Children.Add(error);

        var dialog = CreateDialog(title, id, body);
        dialog.PrimaryButtonText = "保存";
        dialog.DefaultButton = ContentDialogButton.Primary;
        try
        {
            return await ShowDialogAsync(dialog, token, async () =>
            {
                string entered = password.Password;
                if (entered.Length < GalleryVault.MinimumPasswordLength)
                {
                    ShowError(error, "请输入保险箱密码。");
                    password.Focus(FocusState.Programmatic);
                    return false;
                }
                if (!string.Equals(entered, confirm.Password, StringComparison.Ordinal))
                {
                    ShowError(error, "两次输入的密码不一致。");
                    confirm.Focus(FocusState.Programmatic);
                    return false;
                }

                var result = await save(entered);
                if (result.Succeeded) return true;
                if (!token.IsCancellationRequested) ShowError(error, ErrorText(result.Outcome));
                return false;
            }, error: error, commitsChanges: true) == ContentDialogResult.Primary;
        }
        finally
        {
            password.Password = confirm.Password = string.Empty;
        }
    }

    private async Task ShowNoticeAsync(string title, string message, CancellationToken token)
    {
        await ShowDialogAsync(CreateDialog(title, "GalleryVaultNoticeDialog", CreateBody(message), "关闭"), token);
    }

    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog, CancellationToken token,
        Func<Task<bool>>? primary = null, Func<Task<bool>>? secondary = null, InfoBar? error = null,
        bool commitsChanges = false)
    {
        if (token.IsCancellationRequested || _owner.Content?.XamlRoot is not { } xamlRoot)
            return ContentDialogResult.None;

        dialog.XamlRoot = xamlRoot;
        bool showing = false;
        bool commandRunning = false;
        bool dismissed = false;
        Task? pending = null;
        if (primary != null) dialog.PrimaryButtonClick += (_, args) => RunCommand(args, primary);
        if (secondary != null) dialog.SecondaryButtonClick += (_, args) => RunCommand(args, secondary);
        dialog.Closing += (_, args) =>
        {
            if (args.Result != ContentDialogResult.None) return;
            if (commandRunning && commitsChanges && !token.IsCancellationRequested)
            {
                args.Cancel = true;
                return;
            }
            dismissed = true;
        };

        try
        {
            var operation = dialog.ShowAsync();
            showing = true;
            var dispatcher = _owner.DispatcherQueue;
            using var cancellation = token.Register(() =>
            {
                dispatcher.TryEnqueue(() =>
                {
                    if (showing) dialog.Hide();
                });
            });
            ContentDialogResult result = await operation;
            return dismissed || token.IsCancellationRequested ? ContentDialogResult.None : result;
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x8000000E) || ex is InvalidOperationException)
        {
            // A dialog elsewhere in the app can already own this XAML root.
            return ContentDialogResult.None;
        }
        finally
        {
            showing = false;
            if (pending != null) await pending;
        }

        void RunCommand(ContentDialogButtonClickEventArgs args, Func<Task<bool>> action)
        {
            args.Cancel = true;
            if (commandRunning || token.IsCancellationRequested) return;
            commandRunning = true;
            pending = CompleteCommandAsync(args, action);
        }

        async Task CompleteCommandAsync(ContentDialogButtonClickEventArgs args, Func<Task<bool>> action)
        {
            var deferral = args.GetDeferral();
            bool primaryEnabled = dialog.IsPrimaryButtonEnabled;
            bool secondaryEnabled = dialog.IsSecondaryButtonEnabled;
            dialog.IsPrimaryButtonEnabled = false;
            dialog.IsSecondaryButtonEnabled = false;
            if (error != null) error.IsOpen = false;
            try
            {
                bool succeeded = await action();
                if (succeeded && showing && !dismissed && !token.IsCancellationRequested) args.Cancel = false;
            }
            catch (Exception)
            {
                if (error != null && showing && !token.IsCancellationRequested)
                    ShowError(error, "无法完成此操作。请重试。");
            }
            finally
            {
                dialog.IsPrimaryButtonEnabled = primaryEnabled;
                dialog.IsSecondaryButtonEnabled = secondaryEnabled;
                commandRunning = false;
                deferral.Complete();
            }
        }
    }

    private nint OwnerHandle => Win32Interop.GetWindowFromWindowId(_owner.AppWindow.Id);

    private static ContentDialog CreateDialog(string title, string id, StackPanel content, string close = "取消")
    {
        var dialog = new ContentDialog { Title = title, Content = content, CloseButtonText = close };
        AutomationProperties.SetAutomationId(dialog, id);
        return dialog;
    }

    private static StackPanel CreateBody(string description)
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(CreateText(description));
        return body;
    }

    private static TextBlock CreateText(string description) => new()
    {
        Text = description,
        TextWrapping = TextWrapping.Wrap,
    };

    private static PasswordBox CreatePasswordBox(string label, string id)
    {
        var box = new PasswordBox { Header = label };
        AutomationProperties.SetName(box, label);
        AutomationProperties.SetAutomationId(box, id);
        return box;
    }

    private static InfoBar CreateErrorBar()
    {
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        AutomationProperties.SetAutomationId(error, "GalleryVaultError");
        return error;
    }

    private static void ShowError(InfoBar error, string message)
    {
        error.Message = message;
        error.IsOpen = true;
    }

    private static string HelloFallbackText(GalleryVaultOutcome outcome) => outcome switch
    {
        GalleryVaultOutcome.Canceled => "已取消 Windows Hello 验证。可以输入保险箱密码，或重试 Windows Hello。",
        GalleryVaultOutcome.Unavailable => "Windows Hello 当前不可用。可以输入保险箱密码。",
        _ => "Windows Hello 未完成验证。可以输入保险箱密码，或重试 Windows Hello。",
    };

    private static string ErrorText(GalleryVaultOutcome outcome) => outcome switch
    {
        GalleryVaultOutcome.IncorrectPassword => "密码不正确，请重试。",
        GalleryVaultOutcome.InvalidPassword => "密码不符合要求，请检查后重试。",
        GalleryVaultOutcome.Canceled => "已取消验证，未保存更改。",
        GalleryVaultOutcome.Unavailable => "Windows Hello 当前不可用，未保存更改。",
        GalleryVaultOutcome.Changed => "保险箱设置已变化，请关闭此对话框并重新验证。",
        _ => "无法读取或更新保险箱设置。请重新验证后重试。",
    };
}
