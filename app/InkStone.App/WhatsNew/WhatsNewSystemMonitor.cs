using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.UI.ViewManagement;
using InkStone.App.Native;

namespace InkStone.App.WhatsNew;

/// <summary>
/// Live Windows preference monitor for What's New: tracks <c>UISettings.AnimationsEnabled</c> /
/// <c>SPI_GETCLIENTAREAANIMATION</c> (Reduced Motion), <c>AdvancedEffectsEnabled</c> (Mica vs solid fallback),
/// <c>ThemeSettings</c> / <c>ColorValuesChanged</c>, <c>AccessibilitySettings.HighContrast</c>, and
/// <c>WM_SETTINGCHANGE</c> / <c>WM_THEMECHANGED</c> / <c>WM_DPICHANGED</c>, with idempotent zero-leak teardown.
/// </summary>
public sealed class WhatsNewSystemMonitor : IDisposable
{
    private const uint SpiGetClientAreaAnimation = 0x1042;
    private const uint WmSettingChange = 0x001A;
    private const uint WmThemeChanged = 0x031A;
    private const uint WmDpiChanged = 0x02E0;
    private static readonly nuint SubclassId = 0x574E_0120; // 'WN' + 1.2.0

    private delegate nint SubclassProcDelegate(
        nint hWnd,
        uint uMsg,
        nuint wParam,
        nint lParam,
        nuint uIdSubclass,
        nuint dwRefData);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, out int pvParam, uint fWinIni);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProcDelegate pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SubclassProcDelegate pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);

    private readonly DispatcherQueue _dispatcherQueue;
    private readonly AppWindow _appWindow;
    private readonly ThemeSettings _themeSettings;
    private readonly UISettings _uiSettings;
    private readonly AccessibilitySettings? _accessibilitySettings;
    private readonly nint _hwnd;
    private readonly SubclassProcDelegate _subclassProc;
    private bool _subclassInstalled;
    private bool _themeSettingsSubscribed;
    private bool _colorValuesEventSubscribed;
    private bool _animationsEventSubscribed;
    private bool _advancedEffectsEventSubscribed;
    private bool _disposed;
    private bool? _forceReduceMotionForTesting;

    public event Action? PreferencesChanged;
    public event Action? DpiChanged;

    public WhatsNewSystemMonitor(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        _dispatcherQueue = window.DispatcherQueue;
        _appWindow = window.AppWindow;
        _hwnd = SwapChainPanelInterop.GetWindowHandle(window);
        _themeSettings = ThemeSettings.CreateForWindowId(_appWindow.Id);
        _uiSettings = new UISettings();
        try { _accessibilitySettings = new AccessibilitySettings(); } catch { _accessibilitySettings = null; }
        _subclassProc = WindowSubclassProc;

        // Detach ThemeSettings before WM_NCDESTROY (AppWindow.Destroying) so WinAppSDK's noexcept
        // IThemeSettings::remove_Changed never fails DetachWindowFeature during Window.Closed.
        _appWindow.Destroying += OnAppWindowDestroying;
        _themeSettings.Changed += OnThemeSettingsChanged;
        _themeSettingsSubscribed = true;

        try
        {
            _uiSettings.ColorValuesChanged += OnColorValuesChanged;
            _colorValuesEventSubscribed = true;
        }
        catch
        {
            _colorValuesEventSubscribed = false;
        }

        try
        {
            _uiSettings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
            _animationsEventSubscribed = true;
        }
        catch
        {
            _animationsEventSubscribed = false;
        }

        try
        {
            _uiSettings.AdvancedEffectsEnabledChanged += OnAdvancedEffectsEnabledChanged;
            _advancedEffectsEventSubscribed = true;
        }
        catch
        {
            _advancedEffectsEventSubscribed = false;
        }

        if (_hwnd != 0)
        {
            _subclassInstalled = SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0);
        }
    }

    public bool? ForceReduceMotionForTesting
    {
        get => _forceReduceMotionForTesting;
        set
        {
            if (_forceReduceMotionForTesting == value) return;
            _forceReduceMotionForTesting = value;
            NotifyPreferencesChanged();
        }
    }

    public bool IsHighContrast
    {
        get
        {
            try
            {
                return _themeSettings.HighContrast || (_accessibilitySettings?.HighContrast ?? false);
            }
            catch
            {
                return false;
            }
        }
    }

    public bool IsTransparencyEnabled
    {
        get
        {
            try
            {
                return _uiSettings.AdvancedEffectsEnabled;
            }
            catch
            {
                return false;
            }
        }
    }

    public bool ShouldUseMicaBackdrop =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) &&
        MicaController.IsSupported() &&
        IsTransparencyEnabled &&
        !IsHighContrast;

    public bool AnimationsEnabled
    {
        get
        {
            if (_forceReduceMotionForTesting is { } forced)
            {
                return !forced;
            }

            bool win32Enabled = true;
            if (SystemParametersInfoW(SpiGetClientAreaAnimation, 0, out int spiValue, 0))
            {
                win32Enabled = spiValue != 0;
            }

            bool winRtEnabled = true;
            try
            {
                winRtEnabled = _uiSettings.AnimationsEnabled;
            }
            catch
            {
                winRtEnabled = win32Enabled;
            }

            return win32Enabled && winRtEnabled;
        }
    }

    public bool ReduceMotion => !AnimationsEnabled;

    private nint WindowSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (!_disposed)
        {
            if (uMsg is WmSettingChange or WmThemeChanged)
            {
                NotifyPreferencesChanged();
            }
            else if (uMsg == WmDpiChanged)
            {
                _dispatcherQueue.TryEnqueue(() =>
                {
                    if (!_disposed) DpiChanged?.Invoke();
                });
            }
        }

        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private void OnThemeSettingsChanged(ThemeSettings sender, object args) => NotifyPreferencesChanged();
    private void OnColorValuesChanged(UISettings sender, object args) => NotifyPreferencesChanged();
    private void OnAnimationsEnabledChanged(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args) => NotifyPreferencesChanged();
    private void OnAdvancedEffectsEnabledChanged(UISettings sender, object args) => NotifyPreferencesChanged();

    private void NotifyPreferencesChanged()
    {
        if (_disposed) return;
        if (_dispatcherQueue.HasThreadAccess)
        {
            PreferencesChanged?.Invoke();
        }
        else
        {
            _dispatcherQueue.TryEnqueue(() =>
            {
                if (!_disposed) PreferencesChanged?.Invoke();
            });
        }
    }

    private void OnAppWindowDestroying(AppWindow sender, object args)
    {
        DetachThemeSettings();
    }

    private void DetachThemeSettings()
    {
        if (!_themeSettingsSubscribed) return;
        _themeSettingsSubscribed = false;
        try { _themeSettings.Changed -= OnThemeSettingsChanged; } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _appWindow.Destroying -= OnAppWindowDestroying; } catch { }
        DetachThemeSettings();

        if (_colorValuesEventSubscribed)
        {
            try { _uiSettings.ColorValuesChanged -= OnColorValuesChanged; } catch { }
            _colorValuesEventSubscribed = false;
        }

        if (_animationsEventSubscribed)
        {
            try { _uiSettings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged; } catch { }
            _animationsEventSubscribed = false;
        }

        if (_advancedEffectsEventSubscribed)
        {
            try { _uiSettings.AdvancedEffectsEnabledChanged -= OnAdvancedEffectsEnabledChanged; } catch { }
            _advancedEffectsEventSubscribed = false;
        }

        if (_subclassInstalled && _hwnd != 0)
        {
            RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
            _subclassInstalled = false;
        }

        PreferencesChanged = null;
        DpiChanged = null;
    }
}
