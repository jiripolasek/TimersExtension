// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Runtime.InteropServices;
using JPSoftworks.TimersExtension.Models;

namespace JPSoftworks.TimersExtension.Views;

internal sealed unsafe partial class CountdownWindow
{
    private const int PixelUnit = 2;
    private const int LabelFontSize = 16;
    private const int PremultipliedArgb = 0x000E200B; // PixelFormat32bppPARGB
    private const int StopwatchFractionLength = 3;
    private const float StopwatchFractionScale = 0.60f;
    private nuint _gdiPlusToken;
    private nint _fontFamily;
    private nint _textFormat;
    private nint _stopwatchTextFormat;
    private nint _sceneLabelFont;
    private nint _sceneClockFont;
    private nint _sceneFractionFont;
    private int _fractionFontSize;
    private float _clockBaselineOffset;
    private uint _progressTint;

    private void InitializeRenderer()
    {
        var startup = new GraphicsStartup { Version = 1, SuppressExternalCodecs = 1 };
        CheckGraphics(GdiplusStartup(out this._gdiPlusToken, in startup, 0));
        CheckGraphics(GdipCreateFontFamilyFromName("Segoe UI", 0, out this._fontFamily));
        CheckGraphics(GdipCreateStringFormat(0x1000, 0, out this._textFormat)); // StringFormatFlagsNoWrap
        CheckGraphics(GdipSetStringFormatAlign(this._textFormat, 1)); // StringAlignmentCenter
        CheckGraphics(GdipSetStringFormatLineAlign(this._textFormat, 1)); // StringAlignmentCenter
        CheckGraphics(GdipSetStringFormatTrimming(this._textFormat, 3)); // StringTrimmingEllipsisCharacter
        CheckGraphics(GdipStringFormatGetGenericTypographic(out this._stopwatchTextFormat));
        CheckGraphics(GdipSetStringFormatLineAlign(this._stopwatchTextFormat, 1)); // StringAlignmentCenter
        CheckGraphics(GdipGetEmHeight(this._fontFamily, 0, out var emHeight));
        CheckGraphics(GdipGetCellAscent(this._fontFamily, 0, out var ascent));
        CheckGraphics(GdipGetLineSpacing(this._fontFamily, 0, out var lineSpacing));
        this._clockBaselineOffset = (ascent - (lineSpacing / 2f)) / emHeight;
    }

    private void ResetDisplayFonts()
    {
        this.ReplaceDisplayFont(ref this._sceneLabelFont, this.Scale(LabelFontSize));
        ReleaseComObject(ref this._nameTextFormat);
    }

    private void ReplaceDisplayFont(ref nint font, int size)
    {
        CheckGraphics(GdipCreateFont(this._fontFamily, size, 0, PixelUnit, out var replacement));
        _ = GdipDeleteFont(font);
        font = replacement;
    }

    private void ReleaseRenderer()
    {
        this.ReleaseNameRenderer();
        if (this._gdiPlusToken == 0)
        {
            return;
        }

        _ = GdipDeleteFont(this._sceneLabelFont);
        _ = GdipDeleteFont(this._sceneClockFont);
        _ = GdipDeleteFont(this._sceneFractionFont);
        _ = GdipDeleteStringFormat(this._textFormat);
        _ = GdipDeleteStringFormat(this._stopwatchTextFormat);
        _ = GdipDeleteFontFamily(this._fontFamily);
        GdiplusShutdown(this._gdiPlusToken);
    }

    private static void CheckGraphics(int status)
    {
        if (status != 0)
        {
            throw new InvalidOperationException($"Countdown renderer returned GDI+ status {status}.");
        }
    }

    private void Paint()
    {
        var window = this._handle;
        var dc = BeginPaint(window, out var paint);
        if (dc == 0)
        {
            return;
        }

        try
        {
            var dirty = paint.Bounds;
            if (dirty.Left >= dirty.Right || dirty.Top >= dirty.Bottom)
            {
                return;
            }

            this.PaintFrame(dc, dirty);
        }
        finally
        {
            _ = EndPaint(window, in paint);
        }
    }

    private void PaintFrame(nint dc, Rect dirty)
    {
        var buffer = BeginBufferedPaint(dc, in dirty, 2, 0, out var bufferDc); // BPBF_TOPDOWNDIB
        if (buffer != 0)
        {
            var painted = false;
            try
            {
                // GDI+ draws into the premultiplied pixels that the buffered paint API presents to DWM.
                if (GetBufferedPaintBits(buffer, out var pixels, out var rowWidth) == 0
                    && GdipCreateBitmapFromScan0(dirty.Right - dirty.Left, dirty.Bottom - dirty.Top,
                        rowWidth * sizeof(uint), PremultipliedArgb, pixels, out var bitmap) == 0)
                {
                    try
                    {
                        if (GdipGetImageGraphicsContext(bitmap, out var graphics) == 0)
                        {
                            this.PaintScene(graphics, bufferDc, dirty, this._acrylic);
                            painted = true;
                        }
                    }
                    finally
                    {
                        _ = GdipDisposeImage(bitmap);
                    }

                    if (painted)
                    {
                        return;
                    }
                }
            }
            finally
            {
                _ = EndBufferedPaint(buffer, painted ? 1 : 0);
            }
        }

        if (GdipCreateFromHDC(dc, out var directGraphics) == 0)
        {
            this.PaintScene(directGraphics, dc, this._clientBounds, false);
        }
    }

    private void PaintScene(nint graphics, nint dc, Rect dirty, bool transparent)
    {
        // Apply the fade to the composed name so it affects the color glyphs too.
        var nameOpacity = this._nameInHeader && !this._isActive && !this._highContrast
            ? (byte)(this._controlsOpacity * 212 / 255)
            : this._controlsOpacity;
        var blend = new NameBlendFunction { Opacity = nameOpacity, AlphaFormat = 1 }; // AC_SRC_ALPHA
        var parameters = new NamePaintParameters { Size = (uint)sizeof(NamePaintParameters), Blend = &blend };
        nint nameLayer = 0;
        try
        {
            _ = GdipSetPageUnit(graphics, PixelUnit);
            _ = GdipSetTextRenderingHint(graphics, 3); // TextRenderingHintAntiAliasGridFit
            _ = GdipGraphicsClear(graphics, transparent ? 0 : ToArgb(this._background, 255));
            if (GdipCreateSolidFill(this._progressTint, out var brush) != 0)
            {
                return;
            }

            try
            {
                if (this._selection is IReadOnlyTimer && this._progressPixels > 0)
                {
                    _ = GdipFillRectangleI(graphics, brush, -dirty.Left, -dirty.Top,
                        this._progressPixels, this._clientBounds.Bottom);
                }

                if (!this._fullscreen && dirty.Top < this._headerHeight)
                {
                    this.DrawHeader(graphics, brush, dirty);
                }

                this.DrawClock(graphics, brush, dirty);
                if (this._controlsOpacity != 0)
                {
                    nameLayer = this.BeginNamePaint(dc, dirty, &parameters);
                    if (nameLayer == 0)
                    {
                        _ = GdipSetSolidFillColor(brush, ToArgb(this._text, nameOpacity));
                        this.DrawSceneText(graphics, brush, dirty, this._nameBounds, this._sceneLabelFont,
                            this._displayName);
                    }

                    this.DrawFooter(graphics, brush, dirty);
                }
            }
            finally
            {
                _ = GdipDeleteBrush(brush);
            }
        }
        finally
        {
            _ = GdipDeleteGraphics(graphics);
            if (nameLayer != 0)
            {
                _ = EndBufferedPaint(nameLayer, 1);
            }
        }
    }

    private void DrawClock(nint graphics, nint brush, Rect dirty)
    {
        var bounds = this._clockBounds;
        if (!IsVisibleIn(bounds, dirty))
        {
            return;
        }

        _ = GdipSetSolidFillColor(brush, ToArgb(this._text, this.GetClockOpacity()));
        if (this._selection is IReadOnlyStopwatch
            && this._displayTime is { Length: > StopwatchFractionLength } stopwatchText
            && this._sceneFractionFont != 0 && this.DrawStopwatchTime(graphics, brush, dirty, stopwatchText))
        {
            return;
        }

        this.DrawSceneText(graphics, brush, dirty, bounds, this._sceneClockFont, this._displayTime);
    }

    private byte GetClockOpacity()
    {
        if (this._completionPulseStartedAt is not { } startedAt)
        {
            return 255;
        }

        var phase = (Environment.TickCount64 - startedAt) % CompletionPulsePeriodMs;
        var fade = (1 - Math.Cos(2 * Math.PI * phase / CompletionPulsePeriodMs)) / 2;
        return (byte)(255 - Math.Round(192 * fade));
    }

    private bool DrawStopwatchTime(nint graphics, nint brush, Rect dirty, string text)
    {
        var bounds = this._clockBounds;
        var layout = new GraphicsRect { Width = bounds.Right - bounds.Left, Height = bounds.Bottom - bounds.Top };
        var timeLength = text.Length - StopwatchFractionLength;
        var format = this._stopwatchTextFormat;
        fixed (char* time = text)
        {
            var fraction = time + timeLength;
            if (GdipMeasureString(graphics, time, timeLength, this._sceneClockFont, in layout, format, out var main,
                    out _, out _) != 0
                || GdipMeasureString(graphics, fraction, StopwatchFractionLength, this._sceneFractionFont, in layout,
                    format, out var hundredths, out _, out _) != 0)
            {
                return false;
            }

            layout.X = bounds.Left - dirty.Left + ((layout.Width - main.Width - hundredths.Width) / 2f);
            layout.Y = bounds.Top - dirty.Top;
            _ = GdipDrawString(graphics, time, timeLength, this._sceneClockFont, in layout, format, brush);
            layout.X += main.Width;
            // Adjust the smaller text to the baseline of the larger digits.
            layout.Y += (this._clockFontSize - this._fractionFontSize) * this._clockBaselineOffset;
            _ = GdipDrawString(graphics, fraction, StopwatchFractionLength, this._sceneFractionFont, in layout, format,
                brush);
        }

        return true;
    }

    private void DrawFooter(nint graphics, nint brush, Rect dirty)
    {
        if (!IsVisibleIn(this._footerBounds, dirty)
            || GdipCreatePen1(0, this.Scale(1), PixelUnit, out var pen) != 0)
        {
            return;
        }

        try
        {
            _ = GdipSetSmoothingMode(graphics, 4); // SmoothingModeAntiAlias
            var focused = this._keyboardControls ? GetFocus() : 0;
            this.DrawFooterButton(graphics, brush, pen, dirty, this._resetBounds, this._resetButton,
                focused, this._resetAction != ButtonAction.None);
            this.DrawFooterButton(graphics, brush, pen, dirty, this._playbackBounds, this._playbackButton,
                focused, this._actions[0].Action != ButtonAction.None);
            this.DrawFooterButton(graphics, brush, pen, dirty, this._actionsBounds, this._actionsButton, focused, true);
        }
        finally
        {
            _ = GdipDeletePen(pen);
        }
    }

    private void DrawFooterButton(
        nint graphics,
        nint brush,
        nint pen,
        Rect dirty,
        Rect bounds,
        nint button,
        nint focus,
        bool enabled)
    {
        if (!IsVisibleIn(bounds, dirty))
        {
            return;
        }

        var playback = button == this._playbackButton;
        var primary = playback && enabled;
        var highlighted = enabled &&
                          (this._hoveredButton == button || (button == this._actionsButton && this._actionsMenuOpen));
        var unit = this._dpi / 96f;
        var x = ((bounds.Left + bounds.Right) / 2f) - dirty.Left;
        var y = ((bounds.Top + bounds.Bottom) / 2f) - dirty.Top;
        var radius = ((bounds.Right - bounds.Left) / 2f) - ((playback ? 2f : 3f) * unit);
        var diameter = radius * 2f;
        var fill = primary ? this._accent : this._text;
        var fillOpacity = highlighted ? 32 : 14;
        if (primary || this._highContrast)
        {
            fill = primary ? this._accent : this._background;
            fillOpacity = 255;
        }

        _ = GdipSetSolidFillColor(brush, this.FooterColor(fill, fillOpacity));
        _ = GdipFillEllipse(graphics, brush, x - radius, y - radius, diameter, diameter);

        _ = GdipSetPenWidth(pen, unit);
        var foreground = primary ? this._accentText : this._text;
        if (!primary || highlighted)
        {
            var outlineOpacity = this._highContrast ? 255 : highlighted ? 84 : enabled ? 34 : 18;
            _ = GdipSetPenColor(pen, this.FooterColor(foreground, outlineOpacity));
            _ = GdipDrawEllipse(graphics, pen, x - radius, y - radius, diameter, diameter);
        }

        if (button == focus)
        {
            var focusRadius = radius + (1.25f * unit);
            _ = GdipSetPenColor(pen, this.FooterColor(this._text, 255));
            _ = GdipDrawEllipse(graphics, pen, x - focusRadius, y - focusRadius, focusRadius * 2, focusRadius * 2);
        }

        var glyph = this.FooterColor(foreground, enabled ? 255 : 105);
        _ = GdipSetSolidFillColor(brush, glyph);
        if (playback)
        {
            this.DrawPlaybackGlyph(graphics, brush, x, y, unit);
        }
        else if (button == this._resetButton)
        {
            DrawResetGlyph(graphics, pen, x, y, unit, glyph);
        }
        else
        {
            for (var offset = -1; offset <= 1; offset++)
            {
                _ = GdipFillEllipse(graphics, brush, x + ((4 * offset - 1.15f) * unit), y - (1.15f * unit), 2.3f * unit,
                    2.3f * unit);
            }
        }
    }

    private uint FooterColor(uint color, int opacity) => ToArgb(color, (byte)(this._controlsOpacity * opacity / 255));

    private void DrawPlaybackGlyph(nint graphics, nint brush, float x, float y, float unit)
    {
        if (this._actions[0].Action == ButtonAction.Pause)
        {
            var top = y - (5.5f * unit);
            _ = GdipFillRectangle(graphics, brush, x - (4 * unit), top, 2.8f * unit, 11 * unit);
            _ = GdipFillRectangle(graphics, brush, x + (1.2f * unit), top, 2.8f * unit, 11 * unit);
        }
        else
        {
            GraphicsPoint* triangle = stackalloc GraphicsPoint[3]
            {
                new() { X = x - (3.8f * unit), Y = y - (5.8f * unit) }, new() { X = x + (6.2f * unit), Y = y },
                new() { X = x - (3.8f * unit), Y = y + (5.8f * unit) }
            };
            _ = GdipFillPolygon(graphics, brush, triangle, 3, 0); // FillModeAlternate
        }
    }

    private static void DrawResetGlyph(nint graphics, nint pen, float x, float y, float unit, uint color)
    {
        _ = GdipSetPenColor(pen, color);
        _ = GdipSetPenWidth(pen, 1.45f * unit);
        _ = GdipDrawArc(graphics, pen, x - (6 * unit), y - (6 * unit), 12 * unit, 12 * unit, 210, 300);
        var tipX = x - (5.2f * unit);
        var tipY = y - (3 * unit);
        GraphicsPoint* arrow = stackalloc GraphicsPoint[3]
        {
            new() { X = tipX, Y = tipY - (3.7f * unit) }, new() { X = tipX, Y = tipY },
            new() { X = tipX + (3.7f * unit), Y = tipY }
        };
        _ = GdipDrawLines(graphics, pen, arrow, 3);
    }

    private void DrawSceneText(nint graphics, nint brush, Rect dirty, Rect bounds, nint font, string? text)
    {
        if (string.IsNullOrEmpty(text) || font == 0 || !IsVisibleIn(bounds, dirty))
        {
            return;
        }

        var layout = new GraphicsRect
        {
            X = bounds.Left - dirty.Left,
            Y = bounds.Top - dirty.Top,
            Width = bounds.Right - bounds.Left,
            Height = bounds.Bottom - bounds.Top
        };
        fixed (char* characters = text)
        {
            _ = GdipDrawString(graphics, characters, text.Length, font, in layout, this._textFormat, brush);
        }
    }

    private static bool IsVisibleIn(Rect bounds, Rect dirty) =>
        bounds.Left < bounds.Right && bounds.Top < bounds.Bottom
                                   && bounds.Left < dirty.Right && bounds.Right > dirty.Left &&
                                   bounds.Top < dirty.Bottom && bounds.Bottom > dirty.Top;

    private void DrawHeader(nint graphics, nint brush, Rect dirty)
    {
        if (!this._nameInHeader || this._controlsOpacity == 0 || string.IsNullOrEmpty(this._displayName))
        {
            var gripWidth = this.Scale(28);
            var gripHeight = this.Scale(3);
            var gripOpacity = this._highContrast
                ? this._isActive ? 255 : 180
                : this._isActive
                    ? 138
                    : 72;
            _ = GdipSetSolidFillColor(brush, ToArgb(this._text, (byte)gripOpacity));
            _ = GdipFillRectangleI(graphics, brush, ((this._clientBounds.Right - gripWidth) / 2) - dirty.Left,
                ((this._topResizeHeight + this._headerHeight - gripHeight) / 2) - dirty.Top, gripWidth, gripHeight);
        }

        var keyboardFocus = this._keyboardControls && GetFocus() == this._closeButton;
        if (this._hoveredButton == this._closeButton || keyboardFocus)
        {
            _ = GdipSetSolidFillColor(brush, ToArgb(this._text, 38));
            _ = GdipFillRectangleI(graphics, brush, this._closeBounds.Left - dirty.Left,
                this._closeBounds.Top - dirty.Top,
                this._closeBounds.Right - this._closeBounds.Left, this._closeBounds.Bottom - this._closeBounds.Top);
        }

        _ = GdipSetSolidFillColor(brush, ToArgb(this._text, 255));
        this.DrawSceneText(graphics, brush, dirty, this._closeBounds, this._sceneLabelFont, "×");
        if (keyboardFocus)
        {
            _ = GdipFillRectangleI(graphics, brush,
                ((this._closeBounds.Left + this._closeBounds.Right) / 2) - this.Scale(7) - dirty.Left,
                this._closeBounds.Bottom - this.Scale(4) - dirty.Top, this.Scale(14), this.Scale(1));
        }
    }

    private static uint ToArgb(uint color, byte alpha) =>
        ((uint)alpha << 24) | ((color & 0xff) << 16) | (color & 0xff00) | ((color >> 16) & 0xff);

    [UnmanagedCallersOnly]
    private static nint LabelProcedure(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        switch (message)
        {
            case 0x0084: // WM_NCHITTEST
                return -1; // HTTRANSPARENT
            case 0x0014: // WM_ERASEBKGND
                return 1;
            case 0x000F: // WM_PAINT
                // Keep the accessible label and its text while the parent paints the whole frame.
                _ = ValidateRect(hwnd, 0);
                return 0;
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    [LibraryImport("user32.dll")]
    private static partial nint BeginPaint(nint hwnd, out PaintInfo info);

    [LibraryImport("user32.dll")]
    private static partial int EndPaint(nint hwnd, in PaintInfo info);

    [LibraryImport("user32.dll")]
    private static partial int ValidateRect(nint hwnd, nint rect);

    [LibraryImport("uxtheme.dll")]
    private static partial int GetBufferedPaintBits(nint buffer, out nint pixels, out int rowWidth);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdiplusStartup(out nuint token, in GraphicsStartup input, nint output);

    [LibraryImport("gdiplus.dll")]
    private static partial void GdiplusShutdown(nuint token);

    [LibraryImport("gdiplus.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GdipCreateFontFamilyFromName(string name, nint collection, out nint family);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDeleteFontFamily(nint family);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipGetEmHeight(nint family, int style, out ushort emHeight);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipGetCellAscent(nint family, int style, out ushort ascent);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipGetLineSpacing(nint family, int style, out ushort lineSpacing);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipCreateFont(nint family, float size, int style, int unit, out nint font);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDeleteFont(nint font);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipCreateStringFormat(int attributes, ushort language, out nint format);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipStringFormatGetGenericTypographic(out nint format);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetStringFormatAlign(nint format, int alignment);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetStringFormatLineAlign(nint format, int alignment);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetStringFormatTrimming(nint format, int trimming);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDeleteStringFormat(nint format);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipCreateBitmapFromScan0(
        int width,
        int height,
        int stride,
        int format,
        nint scan,
        out nint bitmap);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDisposeImage(nint image);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipGetImageGraphicsContext(nint image, out nint graphics);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipCreateFromHDC(nint dc, out nint graphics);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDeleteGraphics(nint graphics);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipGraphicsClear(nint graphics, uint argb);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetPageUnit(nint graphics, int unit);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetTextRenderingHint(nint graphics, int hint);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipCreateSolidFill(uint argb, out nint brush);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetSolidFillColor(nint brush, uint argb);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDeleteBrush(nint brush);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipFillRectangleI(nint graphics, nint brush, int x, int y, int width, int height);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipFillRectangle(
        nint graphics,
        nint brush,
        float x,
        float y,
        float width,
        float height);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipFillEllipse(nint graphics, nint brush, float x, float y, float width, float height);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetSmoothingMode(nint graphics, int mode);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipFillPolygon(
        nint graphics,
        nint brush,
        GraphicsPoint* points,
        int count,
        int fillMode);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipCreatePen1(uint color, float width, int unit, out nint pen);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDeletePen(nint pen);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetPenWidth(nint pen, float width);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetPenColor(nint pen, uint color);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDrawEllipse(nint graphics, nint pen, float x, float y, float width, float height);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDrawArc(
        nint graphics,
        nint pen,
        float x,
        float y,
        float width,
        float height,
        float startAngle,
        float sweepAngle);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDrawLines(nint graphics, nint pen, GraphicsPoint* points, int count);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDrawString(
        nint graphics,
        char* text,
        int length,
        nint font,
        in GraphicsRect layout,
        nint format,
        nint brush);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipMeasureString(
        nint graphics,
        char* text,
        int length,
        nint font,
        in GraphicsRect layout,
        nint format,
        out GraphicsRect bounds,
        out int fitted,
        out int lines);

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintInfo
    {
        public nint Dc;
        public int Erase;
        public Rect Bounds;
        public int Restore;
        public int Update;
        public fixed byte Reserved[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GraphicsStartup
    {
        public uint Version;
        public nint Callback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GraphicsRect
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GraphicsPoint
    {
        public float X;
        public float Y;
    }
}