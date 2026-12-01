using System;

namespace InkStone.App.Shortcuts;

/// <summary>
/// Pure Win32 European/ISO AltGr filter state machine.
///
/// On German (QWERTZ), French (AZERTY), Spanish, Italian, Nordic, UK-Extended,
/// US-International, and similar ISO keyboard layouts, pressing physical AltGr
/// injects a synthetic pair in Win32:
///   1) WM_KEYDOWN  Left Ctrl  (scanCode=0x1D, extended=false)
///   2) WM_KEYDOWN  Right Alt  (scanCode=0x38, extended=true)
/// with identical GetMessageTime() (or &lt;= 10 ms delta).
///
/// Tracks synthetic LeftCtrl independently from RightAlt so:
///   - Synthetic AltGr NEVER misfires Ctrl+Alt brush resize or Ctrl+Alt+* commands.
///   - Releasing RightAlt BEFORE LeftCtrl does NOT flash a phantom WinModifiers.Control spike.
///   - Pre-held AltGr across focus/pointer-down snapshots stays suppressed on ISO layouts.
///   - Distinct Left/Right Shift and Left/Right Win tracking prevents sticky Right-Shift.
///   - Real Left Ctrl + Left Alt (even 0 ms apart) ALWAYS produces Control | Alt.
///   - Real Left Ctrl held &gt; 10 ms before Right Alt produces Control | Alt.
///   - Non-AltGr layouts (US ANSI / CJK) Right Alt alone produces Alt.
/// </summary>
public sealed class AltGrFilter
{
    public const uint SyntheticPairWindowMs = 10;

    private bool _leftCtrlPhysical;
    private bool _rightCtrlPhysical;
    private bool _leftAltPhysical;
    private bool _rightAltPhysical;
    private bool _leftShiftPhysical;
    private bool _rightShiftPhysical;
    private bool _leftWinPhysical;
    private bool _rightWinPhysical;

    // Track synthetic AltGr suppression independently per key so reverse release
    // order (RightAlt up before LeftCtrl up) never flashes a phantom Ctrl spike.
    private bool _leftCtrlIsSyntheticAltGr;
    private bool _rightAltIsSyntheticAltGr;
    private bool _pendingSyntheticLeftCtrl;
    private uint _lastLeftCtrlDownTimeMs;
    private bool _hasLastLeftCtrlDownTime;
    private bool _nonModifierSinceLeftCtrl;

    public bool IsAltGrActive => _leftCtrlIsSyntheticAltGr || _rightAltIsSyntheticAltGr;

    public WinModifiers EffectiveModifiers
    {
        get
        {
            WinModifiers mods = WinModifiers.None;

            bool effectiveCtrl = _rightCtrlPhysical ||
                (_leftCtrlPhysical && !_leftCtrlIsSyntheticAltGr && !_pendingSyntheticLeftCtrl);
            bool effectiveAlt = _leftAltPhysical ||
                (_rightAltPhysical && !_rightAltIsSyntheticAltGr);
            bool effectiveShift = _leftShiftPhysical || _rightShiftPhysical;
            bool effectiveWin = _leftWinPhysical || _rightWinPhysical;

            if (effectiveCtrl) mods |= WinModifiers.Control;
            if (effectiveAlt) mods |= WinModifiers.Alt;
            if (effectiveShift) mods |= WinModifiers.Shift;
            if (effectiveWin) mods |= WinModifiers.Win;
            return mods;
        }
    }

    public WinModifiers ProcessKey(
        WinScanKey key,
        bool isDown,
        uint timestampMs,
        bool layoutHasAltGr,
        bool peekedRightAltAtSameTime = false)
    {
        if (key == WinScanCodeMap.LeftCtrl)
        {
            if (isDown)
            {
                bool wasDown = _leftCtrlPhysical;
                _leftCtrlPhysical = true;
                if (!wasDown)
                {
                    _lastLeftCtrlDownTimeMs = timestampMs;
                    _hasLastLeftCtrlDownTime = true;
                    _nonModifierSinceLeftCtrl = false;
                }
                if (layoutHasAltGr && peekedRightAltAtSameTime)
                {
                    _pendingSyntheticLeftCtrl = true;
                    _leftCtrlIsSyntheticAltGr = true;
                    _rightAltIsSyntheticAltGr = true;
                }
            }
            else
            {
                _leftCtrlPhysical = false;
                _leftCtrlIsSyntheticAltGr = false;
                _pendingSyntheticLeftCtrl = false;
                _hasLastLeftCtrlDownTime = false;
            }
            return EffectiveModifiers;
        }

        if (key == WinScanCodeMap.RightAlt)
        {
            if (isDown)
            {
                _rightAltPhysical = true;
                if (layoutHasAltGr && _leftCtrlPhysical && !_leftAltPhysical && !_nonModifierSinceLeftCtrl)
                {
                    uint delta = unchecked(timestampMs - _lastLeftCtrlDownTimeMs);
                    if (_pendingSyntheticLeftCtrl || (_hasLastLeftCtrlDownTime && delta <= SyntheticPairWindowMs))
                    {
                        _leftCtrlIsSyntheticAltGr = true;
                        _rightAltIsSyntheticAltGr = true;
                        _pendingSyntheticLeftCtrl = false;
                    }
                }
            }
            else
            {
                _rightAltPhysical = false;
                _rightAltIsSyntheticAltGr = false;
                // Keep _leftCtrlIsSyntheticAltGr latched until LeftCtrl itself releases!
            }
            return EffectiveModifiers;
        }

        if (key == WinScanCodeMap.RightCtrl)
        {
            _rightCtrlPhysical = isDown;
            return EffectiveModifiers;
        }

        if (key == WinScanCodeMap.LeftAlt)
        {
            _leftAltPhysical = isDown;
            return EffectiveModifiers;
        }

        if (key == WinScanCodeMap.LeftShift)
        {
            _leftShiftPhysical = isDown;
            return EffectiveModifiers;
        }

        if (key == WinScanCodeMap.RightShift)
        {
            _rightShiftPhysical = isDown;
            return EffectiveModifiers;
        }

        if (key == WinScanCodeMap.LeftWin)
        {
            _leftWinPhysical = isDown;
            return EffectiveModifiers;
        }

        if (key == WinScanCodeMap.RightWin)
        {
            _rightWinPhysical = isDown;
            return EffectiveModifiers;
        }

        if (isDown && _leftCtrlPhysical && !_rightAltPhysical)
        {
            _nonModifierSinceLeftCtrl = true;
            _pendingSyntheticLeftCtrl = false;
        }

        return EffectiveModifiers;
    }

    /// <summary>
    /// Synchronizes distinct left/right physical modifier states (e.g. on pointer down)
    /// while preventing sticky Right-Shift/Right-Win and suppressing pre-held ISO AltGr.
    /// </summary>
    public WinModifiers SyncModifierSnapshot(
        bool leftCtrl,
        bool rightCtrl,
        bool leftAlt,
        bool rightAlt,
        bool leftShift,
        bool rightShift,
        bool leftWin,
        bool rightWin,
        bool layoutHasAltGr)
    {
        _leftCtrlPhysical = leftCtrl;
        _rightCtrlPhysical = rightCtrl;
        _leftAltPhysical = leftAlt;
        _rightAltPhysical = rightAlt;
        _leftShiftPhysical = leftShift;
        _rightShiftPhysical = rightShift;
        _leftWinPhysical = leftWin;
        _rightWinPhysical = rightWin;

        if (!leftCtrl)
        {
            _leftCtrlIsSyntheticAltGr = false;
            _pendingSyntheticLeftCtrl = false;
        }
        if (!rightAlt)
        {
            _rightAltIsSyntheticAltGr = false;
        }

        // Pre-held AltGr on an ISO layout (e.g. held before clicking into canvas) presents
        // as LeftCtrl + RightAlt without LeftAlt/RightCtrl; suppress unless real LeftCtrl was proven.
        if (layoutHasAltGr && leftCtrl && rightAlt && !leftAlt && !rightCtrl && !_nonModifierSinceLeftCtrl)
        {
            bool realCtrlBeforeRightAlt = _hasLastLeftCtrlDownTime && !_leftCtrlIsSyntheticAltGr && !_rightAltIsSyntheticAltGr;
            if (!realCtrlBeforeRightAlt)
            {
                _leftCtrlIsSyntheticAltGr = true;
                _rightAltIsSyntheticAltGr = true;
            }
        }

        return EffectiveModifiers;
    }

    public void Reset()
    {
        _leftCtrlPhysical = false;
        _rightCtrlPhysical = false;
        _leftAltPhysical = false;
        _rightAltPhysical = false;
        _leftShiftPhysical = false;
        _rightShiftPhysical = false;
        _leftWinPhysical = false;
        _rightWinPhysical = false;
        _leftCtrlIsSyntheticAltGr = false;
        _rightAltIsSyntheticAltGr = false;
        _pendingSyntheticLeftCtrl = false;
        _hasLastLeftCtrlDownTime = false;
        _nonModifierSinceLeftCtrl = false;
    }
}
