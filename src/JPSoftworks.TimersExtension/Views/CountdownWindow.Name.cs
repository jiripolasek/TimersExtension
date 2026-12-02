// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Globalization;
using System.Runtime.InteropServices;

namespace JPSoftworks.TimersExtension.Views;

internal sealed unsafe partial class CountdownWindow
{
    private static readonly Guid Direct2DFactoryId = new("bb12d362-daee-4b9a-aa1d-14ba401cfa1f");
    private static readonly Guid DirectWriteFactoryId = new("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");
    private nint _nameDrawingFactory;
    private nint _nameTextFactory;
    private nint _nameTarget;
    private nint _nameBrush;
    private nint _nameTextFormat;

    private nint BeginNamePaint(nint dc, Rect dirty, NamePaintParameters* parameters)
    {
        if (this._displayName is not { Length: > 0 } text || !IsVisibleIn(this._nameBounds, dirty)
                                                          || !this.EnsureNameTextFormat() || !this.EnsureNameTarget())
        {
            return 0;
        }

        var bounds = this._nameBounds;
        var layer = BeginBufferedPaint(dc, in bounds, 2, (nint)parameters, out var layerDc); // BPBF_TOPDOWNDIB
        if (layer == 0)
        {
            return 0;
        }

        var drawn = false;
        try
        {
            drawn = this.DrawNameLayer(layerDc, &bounds, text);
            return drawn ? layer : 0;
        }
        finally
        {
            if (!drawn)
            {
                _ = EndBufferedPaint(layer, 0);
                this.ReleaseNameTarget();
            }
        }
    }

    private bool DrawNameLayer(nint dc, Rect* bounds, string text)
    {
        var target = this._nameTarget;
        var methods = ComVTable(target);
        var bindDc = (delegate* unmanaged[Stdcall]<nint, nint, Rect*, int>)methods[57]; // BindDC
        if (bindDc(target, dc, bounds) < 0)
        {
            return false;
        }

        var beginDraw = (delegate* unmanaged[Stdcall]<nint, void>)methods[48]; // BeginDraw
        var clear = (delegate* unmanaged[Stdcall]<nint, float*, void>)methods[47]; // Clear
        var drawText
            = (delegate* unmanaged[Stdcall]<nint, char*, uint, nint, float*, nint, int, int, void>)methods
                [27]; // DrawText
        var endDraw = (delegate* unmanaged[Stdcall]<nint, ulong*, ulong*, int>)methods[49]; // EndDraw
        var brush = this._nameBrush;
        var setColor = (delegate* unmanaged[Stdcall]<nint, float*, void>)ComVTable(brush)[8]; // SetColor
        var color = this._text;
        float* rgba = stackalloc float[4]
        {
            (color & 0xff) / 255f, ((color >> 8) & 0xff) / 255f, ((color >> 16) & 0xff) / 255f, 1f
        };
        float* layout = stackalloc float[4] { 0, 0, bounds->Right - bounds->Left, bounds->Bottom - bounds->Top };

        beginDraw(target);
        clear(target, null); // Transparent black
        setColor(brush, rgba);
        fixed (char* characters = text)
        {
            const int clipAndEnableColorFonts = 0x6;
            drawText(target, characters, (uint)text.Length, this._nameTextFormat, layout, brush,
                clipAndEnableColorFonts, 0);
        }

        return endDraw(target, null, null) >= 0;
    }

    private bool EnsureNameTarget()
    {
        if (this._nameTarget != 0)
        {
            return true;
        }

        if (this._nameDrawingFactory == 0
            && D2D1CreateFactory(0, in Direct2DFactoryId, 0, out this._nameDrawingFactory) < 0)
        {
            return false;
        }

        var factory = this._nameDrawingFactory;
        var createTarget
            = (delegate* unmanaged[Stdcall]<nint, NameTargetProperties*, out nint, int>)ComVTable(factory)
                [16]; // CreateDCRenderTarget
        var properties = new NameTargetProperties
        {
            PixelFormat = 87, // DXGI_FORMAT_B8G8R8A8_UNORM
            AlphaMode = 1, // D2D1_ALPHA_MODE_PREMULTIPLIED
            DpiX = 96,
            DpiY = 96
        };
        if (createTarget(factory, &properties, out this._nameTarget) < 0)
        {
            return false;
        }

        var target = this._nameTarget;
        var methods = ComVTable(target);
        var setTextAntialiasMode = (delegate* unmanaged[Stdcall]<nint, int, void>)methods[34]; // SetTextAntialiasMode
        setTextAntialiasMode(target, 2); // D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE
        var createBrush
            = (delegate* unmanaged[Stdcall]<nint, float*, nint, out nint, int>)methods[8]; // CreateSolidColorBrush
        float* color = stackalloc float[4] { 0, 0, 0, 1 };
        if (createBrush(target, color, 0, out this._nameBrush) >= 0)
        {
            return true;
        }

        this.ReleaseNameTarget();
        return false;
    }

    private bool EnsureNameTextFormat()
    {
        if (this._nameTextFormat != 0)
        {
            return true;
        }

        if (this._nameTextFactory == 0 &&
            DWriteCreateFactory(0, in DirectWriteFactoryId, out this._nameTextFactory) < 0)
        {
            return false;
        }

        var factory = this._nameTextFactory;
        var methods = ComVTable(factory);
        var createFormat
            = (delegate* unmanaged[Stdcall]<nint, char*, nint, int, int, int, float, char*, out nint, int>)methods
                [15]; // CreateTextFormat
        nint format;
        fixed (char* family = "Segoe UI", locale = CultureInfo.CurrentUICulture.Name)
        {
            if (createFormat(factory, family, 0, 400, 0, 5, this.Scale(LabelFontSize), locale, out format) < 0)
            {
                return false;
            }
        }

        var formatMethods = ComVTable(format);
        var setTextAlignment = (delegate* unmanaged[Stdcall]<nint, int, int>)formatMethods[3]; // SetTextAlignment
        var setParagraphAlignment
            = (delegate* unmanaged[Stdcall]<nint, int, int>)formatMethods[4]; // SetParagraphAlignment
        var setWordWrapping = (delegate* unmanaged[Stdcall]<nint, int, int>)formatMethods[5]; // SetWordWrapping
        var setTrimming = (delegate* unmanaged[Stdcall]<nint, NameTrimming*, nint, int>)formatMethods[9]; // SetTrimming
        var createEllipsis
            = (delegate* unmanaged[Stdcall]<nint, nint, out nint, int>)methods[20]; // CreateEllipsisTrimmingSign
        const int center = 2;
        const int noWrap = 1;
        var trimming = new NameTrimming { Granularity = 1 }; // DWRITE_TRIMMING_GRANULARITY_CHARACTER
        nint ellipsis = 0;
        var configured = setTextAlignment(format, center) >= 0 && setParagraphAlignment(format, center) >= 0
                                                               && setWordWrapping(format, noWrap) >= 0 &&
                                                               createEllipsis(factory, format, out ellipsis) >= 0
                                                               && setTrimming(format, &trimming, ellipsis) >= 0;
        ReleaseComObject(ref ellipsis);
        if (!configured)
        {
            ReleaseComObject(ref format);
            return false;
        }

        this._nameTextFormat = format;
        return true;
    }

    private void ReleaseNameTarget()
    {
        ReleaseComObject(ref this._nameBrush);
        ReleaseComObject(ref this._nameTarget);
    }

    private void ReleaseNameRenderer()
    {
        this.ReleaseNameTarget();
        ReleaseComObject(ref this._nameDrawingFactory);
        ReleaseComObject(ref this._nameTextFormat);
        ReleaseComObject(ref this._nameTextFactory);
    }

    // Use the Windows SDK COM slots directly so the renderer also works in Native AOT.
    private static void** ComVTable(nint instance) => *(void***)instance;

    private static void ReleaseComObject(ref nint instance)
    {
        if (instance != 0)
        {
            var release = (delegate* unmanaged[Stdcall]<nint, uint>)ComVTable(instance)[2]; // IUnknown::Release
            _ = release(instance);
            instance = 0;
        }
    }

    [LibraryImport("d2d1.dll")]
    private static partial int D2D1CreateFactory(int type, in Guid iid, nint options, out nint factory);

    [LibraryImport("dwrite.dll")]
    private static partial int DWriteCreateFactory(int type, in Guid iid, out nint factory);

    [StructLayout(LayoutKind.Sequential)]
    private struct NameTargetProperties
    {
        public int TargetType;
        public int PixelFormat;
        public int AlphaMode;
        public float DpiX;
        public float DpiY;
        public int Usage;
        public int MinFeatureLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NameTrimming
    {
        public int Granularity;
        public uint Delimiter;
        public uint DelimiterCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NamePaintParameters
    {
        public uint Size;
        public uint Flags;
        public nint Exclude;
        public NameBlendFunction* Blend;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NameBlendFunction
    {
        public byte Operation;
        public byte Flags;
        public byte Opacity;
        public byte AlphaFormat;
    }
}