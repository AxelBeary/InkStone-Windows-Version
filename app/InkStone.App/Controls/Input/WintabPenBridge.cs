using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using InkStone.App.Shortcuts;
using Microsoft.UI.Input;
using Windows.Foundation;

namespace InkStone.App.Controls.Input;

/// <summary>
/// Optional dynamic Wintab (wintab32.dll) digitizer bridge for tablet drivers running
/// outside Windows Ink mode. Decodes WT_PROXIMITY, TPS_INVERT, CSR_TYPE_ERASER, and
/// stylus barrel/side buttons with strict zero-stickiness teardown on leave/cancel/dispose.
/// Remains cleanly dormant when wintab32.dll is absent or no Wintab packets arrive.
/// </summary>
internal sealed unsafe class WintabPenBridge : IDisposable
{
    private const uint WtPacket = 0x7FF0;
    private const uint WtProximity = 0x7FF5;

    private const uint WtiDefContext = 3;
    private const uint WtiDefSysCtx = 4;
    private const uint WtiDevices = 100;
    private const uint WtiCursors = 200;
    private const uint CsrName = 1;
    private const uint DvcNPressure = 15;
    private const uint DvcOrientation = 17;
    private const uint CsrType = 20;

    private const uint CxoSystem = 0x0001;
    private const uint CxoMessages = 0x0004;

    private const uint PkCursor = 0x0020;
    private const uint PkButtons = 0x0040;
    private const uint PkX = 0x0080;
    private const uint PkY = 0x0100;
    private const uint PkNormalPressure = 0x0400;
    private const uint PkOrientation = 0x1000;
    private const uint PkStatus = 0x0004;
    private const uint PkTime = 0x0008;
    private const uint PacketDataMask = PkStatus | PkTime | PkCursor | PkButtons | PkX | PkY | PkNormalPressure | PkOrientation;

    private const uint WintabPointerId = 0x57540001u;

    private readonly nint _library;
    private nint _context;
    private readonly Func<int, int, Point> _screenToDip;
    private readonly Action<PenEvent, CanvasPoint> _deliver;
    private readonly WtInfoDelegate _wtInfo;
    private readonly WtCloseDelegate _wtClose;
    private readonly WtPacketDelegate _wtPacket;
    private readonly Dictionary<uint, bool> _cursorEraserCache = [];

    private readonly float _maxPressure;
    private readonly float _maxAzimuth;
    private readonly float _maxAltitude;
    private readonly float _maxTwist;

    private bool _inProximity;
    private bool _hasPacketInProximity;
    private bool _inContact;
    private uint _frameCounter;
    private CanvasPoint _lastPoint;
    private bool _disposed;

    /// <summary>
    /// True ONLY while an active Wintab driver is in proximity and delivering live packets.
    /// Used by the hosting HWND to arbitrate and suppress duplicate pointer messages.
    /// </summary>
    internal bool IsActiveStream => !_disposed && _context != 0 && _inProximity && _hasPacketInProximity;

    private WintabPenBridge(
        nint library,
        nint context,
        WtInfoDelegate wtInfo,
        WtCloseDelegate wtClose,
        WtPacketDelegate wtPacket,
        float maxPressure,
        float maxAzimuth,
        float maxAltitude,
        float maxTwist,
        Func<int, int, Point> screenToDip,
        Action<PenEvent, CanvasPoint> deliver)
    {
        _library = library;
        _context = context;
        _wtInfo = wtInfo;
        _wtClose = wtClose;
        _wtPacket = wtPacket;
        _maxPressure = MathF.Max(1f, maxPressure);
        _maxAzimuth = MathF.Max(1f, maxAzimuth);
        _maxAltitude = MathF.Max(1f, maxAltitude);
        _maxTwist = MathF.Max(1f, maxTwist);
        _screenToDip = screenToDip;
        _deliver = deliver;
    }

    internal static WintabPenBridge? TryCreate(
        nint hwnd,
        Func<int, int, Point> screenToDip,
        Action<PenEvent, CanvasPoint> deliver)
    {
        if (hwnd == 0 || !NativeLibrary.TryLoad("wintab32.dll", out nint lib))
            return null;

        try
        {
            if (!NativeLibrary.TryGetExport(lib, "WTInfoW", out nint pInfo) ||
                !NativeLibrary.TryGetExport(lib, "WTOpenW", out nint pOpen) ||
                !NativeLibrary.TryGetExport(lib, "WTClose", out nint pClose) ||
                !NativeLibrary.TryGetExport(lib, "WTPacket", out nint pPacket))
            {
                NativeLibrary.Free(lib);
                return null;
            }

            var wtInfo = Marshal.GetDelegateForFunctionPointer<WtInfoDelegate>(pInfo);
            var wtOpen = Marshal.GetDelegateForFunctionPointer<WtOpenDelegate>(pOpen);
            var wtClose = Marshal.GetDelegateForFunctionPointer<WtCloseDelegate>(pClose);
            var wtPacket = Marshal.GetDelegateForFunctionPointer<WtPacketDelegate>(pPacket);

            LogContextW lc = default;
            if (wtInfo(WtiDefSysCtx, 0, &lc) == 0 && wtInfo(WtiDefContext, 0, &lc) == 0)
            {
                NativeLibrary.Free(lib);
                return null;
            }

            lc.Options |= CxoSystem | CxoMessages;
            lc.PktData = PacketDataMask;
            lc.PktMode = 0;
            lc.MoveMask = PacketDataMask;
            lc.BtnUpMask = lc.BtnDnMask;

            // Map Wintab output coordinates directly to Windows virtual screen pixels.
            lc.OutOrgX = GetSystemMetrics(76); // SM_XVIRTUALSCREEN
            lc.OutOrgY = GetSystemMetrics(77); // SM_YVIRTUALSCREEN
            lc.OutExtX = GetSystemMetrics(78); // SM_CXVIRTUALSCREEN
            lc.OutExtY = -GetSystemMetrics(79); // Negative height flips Wintab Y-up to Windows Y-down

            Axis pressureAxis = default;
            float maxPressure = wtInfo(WtiDevices, DvcNPressure, &pressureAxis) > 0 && pressureAxis.Max > 0
                ? pressureAxis.Max
                : 1024f;

            Axis* orientAxes = stackalloc Axis[3];
            float maxAz = 3600f, maxAlt = 900f, maxTw = 3600f;
            if (wtInfo(WtiDevices, DvcOrientation, orientAxes) >= sizeof(Axis) * 2)
            {
                if (orientAxes[0].Max > 0) maxAz = orientAxes[0].Max;
                if (orientAxes[1].Max > 0) maxAlt = orientAxes[1].Max;
                if (orientAxes[2].Max > 0) maxTw = orientAxes[2].Max;
            }

            nint ctx = wtOpen(hwnd, &lc, true);
            if (ctx == 0)
            {
                NativeLibrary.Free(lib);
                return null;
            }

            return new WintabPenBridge(lib, ctx, wtInfo, wtClose, wtPacket,
                maxPressure, maxAz, maxAlt, maxTw, screenToDip, deliver);
        }
        catch
        {
            NativeLibrary.Free(lib);
            return null;
        }
    }

    internal bool TryProcessMessage(uint message, nuint wParam, nint lParam)
    {
        if (_disposed || _context == 0) return false;

        if (message == WtProximity)
        {
            bool entering = (lParam.ToInt64() & 0xFFFF) != 0;
            if (entering)
            {
                _inProximity = true;
            }
            else
            {
                LeaveProximity();
            }
            return true;
        }

        if (message == WtPacket)
        {
            nint hctx = lParam;
            if (hctx != _context) return false;

            WintabPacket pkt = default;
            if (!_wtPacket(hctx, (uint)wParam, &pkt))
                return true;

            _inProximity = true;
            _hasPacketInProximity = true;
            DispatchPacket(in pkt);
            return true;
        }

        return false;
    }

    internal void ResetState(bool emitCancel)
    {
        if (!_inProximity && !_inContact && !_hasPacketInProximity) return;
        bool hadContact = _inContact;
        _inProximity = false;
        _hasPacketInProximity = false;
        _inContact = false;

        if (emitCancel && hadContact)
        {
            var canceled = _lastPoint with
            {
                IsInContact = false,
                IsInRange = false,
                IsCanceled = true,
                IsEraser = false,
                IsInverted = false,
                IsLeftButtonPressed = false,
                IsRightButtonPressed = false,
                IsBarrelButtonPressed = false,
            };
            _deliver(PenEvent.Canceled, canceled);
        }
    }

    private void LeaveProximity()
    {
        bool wasActive = _hasPacketInProximity;
        bool wasContact = _inContact;
        _inProximity = false;
        _hasPacketInProximity = false;
        _inContact = false;

        if (!wasActive) return;

        var exitPoint = _lastPoint with
        {
            IsInContact = false,
            IsInRange = false,
            IsCanceled = false,
            IsEraser = false,
            IsInverted = false,
            IsLeftButtonPressed = false,
            IsRightButtonPressed = false,
            IsMiddleButtonPressed = false,
            IsBarrelButtonPressed = false,
        };

        if (wasContact)
            _deliver(PenEvent.Released, exitPoint);
        _deliver(PenEvent.Exited, exitPoint);
    }

    private void DispatchPacket(in WintabPacket pkt)
    {
        Point pos = _screenToDip(pkt.X, pkt.Y);
        bool isInverted = WintabEraserDetector.IsWintabEraser(pkt.Status, 0u) || IsCursorEraser(pkt.Cursor);
        bool isBarrel = (pkt.Buttons & 0x02) != 0;
        bool isMiddle = (pkt.Buttons & 0x04) != 0;
        bool isTipPressed = (pkt.Buttons & 0x01) != 0 || pkt.NormalPressure > 0;
        bool isRight = isBarrel && (isTipPressed || (pkt.Buttons & 0x02) != 0);
        bool isLeft = isTipPressed && !isBarrel && !isMiddle;
        bool isInContact = isTipPressed || isBarrel;
        float pressure = Math.Clamp(pkt.NormalPressure / _maxPressure, 0f, 1f);

        var (tiltX, tiltY, twist) = DecodeOrientation(pkt.Azimuth, pkt.Altitude, pkt.Twist);
        ulong us = (ulong)(Stopwatch.GetTimestamp() * (1_000_000d / Stopwatch.Frequency));

        var point = new CanvasPoint(
            Position: pos,
            PointerId: WintabPointerId,
            FrameId: ++_frameCounter,
            Timestamp: us,
            PointerDeviceType: PointerDeviceType.Pen,
            IsInContact: isInContact,
            IsInRange: true,
            IsCanceled: false,
            IsLeftButtonPressed: isLeft,
            IsMiddleButtonPressed: isMiddle,
            IsEraser: isInverted,
            Pressure: pressure,
            XTilt: tiltX,
            YTilt: tiltY,
            Twist: twist,
            IsRightButtonPressed: isRight,
            IsBarrelButtonPressed: isBarrel,
            IsInverted: isInverted);

        _lastPoint = point;

        if (!_inContact && isInContact)
        {
            _inContact = true;
            _deliver(PenEvent.Pressed, point);
        }
        else if (_inContact && !isInContact)
        {
            _inContact = false;
            _deliver(PenEvent.Released, point);
        }
        else
        {
            _deliver(PenEvent.Moved, point);
        }
    }

    private bool IsCursorEraser(uint cursorIndex)
    {
        if (_cursorEraserCache.TryGetValue(cursorIndex, out bool cached))
            return cached;

        uint csrType = 0;
        _wtInfo(WtiCursors + cursorIndex, CsrType, &csrType);

        string? csrName = null;
        char* nameBuf = stackalloc char[64];
        uint nameBytes = _wtInfo(WtiCursors + cursorIndex, CsrName, nameBuf);
        if (nameBytes >= 2)
        {
            int maxChars = Math.Min(63, (int)(nameBytes / 2));
            nameBuf[maxChars] = '\0';
            csrName = new string(nameBuf);
        }

        bool isEraser = WintabEraserDetector.IsWintabEraser(0u, csrType, csrName);
        _cursorEraserCache[cursorIndex] = isEraser;
        return isEraser;
    }

    private (float TiltX, float TiltY, float Twist) DecodeOrientation(int az, int alt, int tw)
    {
        float altitudeDeg = Math.Clamp(MathF.Abs(alt) / _maxAltitude * 90f, 0f, 90f);
        float tiltMag = 90f - altitudeDeg;
        float azimuthRad = (az / _maxAzimuth) * (MathF.PI * 2f);
        float tiltX = MathF.Sin(azimuthRad) * tiltMag;
        float tiltY = -MathF.Cos(azimuthRad) * tiltMag;
        float twistDeg = (tw / _maxTwist) * 360f;
        return (tiltX, tiltY, twistDeg);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ResetState(emitCancel: false);
        if (_context != 0)
        {
            try { _wtClose(_context); }
            catch { }
            _context = 0;
        }
        if (_library != 0)
        {
            NativeLibrary.Free(_library);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Axis
    {
        public int Min;
        public int Max;
        public uint Units;
        public uint Resolution;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LogContextW
    {
        public fixed char Name[40];
        public uint Options;
        public uint Status;
        public uint Locks;
        public uint MsgBase;
        public uint Device;
        public uint PktRate;
        public uint PktData;
        public uint PktMode;
        public uint MoveMask;
        public uint BtnDnMask;
        public uint BtnUpMask;
        public int InOrgX, InOrgY, InOrgZ;
        public int InExtX, InExtY, InExtZ;
        public int OutOrgX, OutOrgY, OutOrgZ;
        public int OutExtX, OutExtY, OutExtZ;
        public uint SensX, SensY, SensZ;
        public int SysMode;
        public int SysOrgX, SysOrgY;
        public int SysExtX, SysExtY;
        public uint SysSensX, SysSensY;
    }

    // Field layout strictly matches PacketDataMask bit order (low bit -> high bit).
    [StructLayout(LayoutKind.Sequential)]
    private struct WintabPacket
    {
        public uint Status;         // PK_STATUS (0x0004)
        public uint Time;           // PK_TIME (0x0008)
        public uint Cursor;         // PK_CURSOR (0x0020)
        public uint Buttons;        // PK_BUTTONS (0x0040)
        public int X;               // PK_X (0x0080)
        public int Y;               // PK_Y (0x0100)
        public uint NormalPressure; // PK_NORMAL_PRESSURE (0x0400)
        public int Azimuth;         // PK_ORIENTATION (0x1000)
        public int Altitude;
        public int Twist;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint WtInfoDelegate(uint category, uint index, void* output);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WtOpenDelegate(nint hwnd, LogContextW* logContext, [MarshalAs(UnmanagedType.Bool)] bool enable);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool WtCloseDelegate(nint hctx);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool WtPacketDelegate(nint hctx, uint serial, void* pkt);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
