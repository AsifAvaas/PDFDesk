using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PDFDesk.Desktop.Services;

public enum PrintSizingMode
{
    Fit,
    ActualSize,
    ShrinkOversized,
    CustomScale
}

public enum PrintOrientationMode
{
    Auto,
    Portrait,
    Landscape
}

public sealed record PrintJobOptions(
    string PrinterName,
    int Copies,
    bool Grayscale,
    IReadOnlyList<int> PageIndices,
    PrintSizingMode SizingMode,
    int CustomScalePercent,
    PrintOrientationMode Orientation);

public sealed record RenderedPrintPage(
    byte[] BgraPixels,
    int PixelWidth,
    int PixelHeight,
    double WidthPoints,
    double HeightPoints);

/// <summary>
/// Native Windows GDI + WinSpool printing service (enumerates installed printers and prints
/// rendered 300-DPI PDF pages directly to any physical or virtual Windows printer), with
/// cross-platform lpr fallback on macOS/Linux.
/// </summary>
public static class PrintService
{
    private const uint PRINTER_ENUM_LOCAL = 0x00000002;
    private const uint PRINTER_ENUM_CONNECTIONS = 0x00000004;

    private const int HORZRES = 8;
    private const int VERTRES = 10;
    private const int LOGPIXELSX = 88;
    private const int LOGPIXELSY = 90;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;
    private const uint SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PRINTER_INFO_4
    {
        public string? pPrinterName;
        public string? pServerName;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DOCINFO
    {
        public int cbSize;
        public string? lpszDocName;
        public string? lpszOutput;
        public string? lpszDatatype;
        public uint fwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumPrintersW(
        uint Flags,
        string? Name,
        uint Level,
        IntPtr pPrinterEnum,
        uint cbBuf,
        out uint pcbNeeded,
        out uint pcReturned);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDefaultPrinterW(StringBuilder? pszBuffer, ref int pcchBuffer);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDCW(string lpszDriver, string lpszDevice, string? lpszOutput, IntPtr lpInitData);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int StartDocW(IntPtr hdc, ref DOCINFO lpdi);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int EndDoc(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int StartPage(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int EndPage(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int StretchDIBits(
        IntPtr hdc,
        int xDest,
        int yDest,
        int DestWidth,
        int DestHeight,
        int xSrc,
        int ySrc,
        int SrcWidth,
        int SrcHeight,
        IntPtr lpBits,
        ref BITMAPINFOHEADER lpbmi,
        uint iUsage,
        uint rop);

    public static IReadOnlyList<string> GetInstalledPrinters()
    {
        if (!OperatingSystem.IsWindows())
        {
            return ["System Default Printer"];
        }

        var flags = PRINTER_ENUM_LOCAL | PRINTER_ENUM_CONNECTIONS;
        EnumPrintersW(flags, null, 4, IntPtr.Zero, 0, out var needed, out _);
        if (needed == 0)
        {
            return [];
        }

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!EnumPrintersW(flags, null, 4, buffer, needed, out _, out var returned))
            {
                return [];
            }

            var result = new List<string>((int)returned);
            var structSize = Marshal.SizeOf<PRINTER_INFO_4>();
            for (var i = 0; i < returned; i++)
            {
                var info = Marshal.PtrToStructure<PRINTER_INFO_4>(IntPtr.Add(buffer, i * structSize));
                if (!string.IsNullOrWhiteSpace(info.pPrinterName))
                {
                    result.Add(info.pPrinterName);
                }
            }

            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static string? GetDefaultPrinterName()
    {
        if (!OperatingSystem.IsWindows())
        {
            return "System Default Printer";
        }

        var len = 0;
        GetDefaultPrinterW(null, ref len);
        if (len <= 0)
        {
            return null;
        }

        var sb = new StringBuilder(len);
        return GetDefaultPrinterW(sb, ref len) ? sb.ToString() : null;
    }

    /// <summary>
    /// Prints rendered 300-DPI BGRA pages directly to the selected Windows printer via native GDI.
    /// </summary>
    public static void PrintRenderedPagesWindows(
        string documentName,
        IReadOnlyList<RenderedPrintPage> pages,
        PrintJobOptions options)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Direct GDI printing is Windows-only.");
        }

        if (pages.Count == 0)
        {
            throw new InvalidOperationException("No pages selected to print.");
        }

        var hdc = CreateDCW("WINSPOOL", options.PrinterName, null, IntPtr.Zero);
        if (hdc == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not open printer '{options.PrinterName}'.");
        }

        try
        {
            var docInfo = new DOCINFO
            {
                cbSize = Marshal.SizeOf<DOCINFO>(),
                lpszDocName = documentName
            };

            if (StartDocW(hdc, ref docInfo) <= 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to start print job on '{options.PrinterName}'.");
            }

            try
            {
                var pageResX = Math.Max(1, GetDeviceCaps(hdc, HORZRES));
                var pageResY = Math.Max(1, GetDeviceCaps(hdc, VERTRES));
                var dpiX = Math.Max(72, GetDeviceCaps(hdc, LOGPIXELSX));
                var dpiY = Math.Max(72, GetDeviceCaps(hdc, LOGPIXELSY));
                var copies = Math.Clamp(options.Copies, 1, 99);

                for (var copy = 0; copy < copies; copy++)
                {
                    foreach (var page in pages)
                    {
                        if (StartPage(hdc) <= 0)
                        {
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "StartPage failed.");
                        }

                        var pixels = options.Grayscale ? ConvertToGrayscale(page.BgraPixels) : page.BgraPixels;
                        var (destX, destY, destW, destH) = ComputeDestinationRect(
                            page, pageResX, pageResY, dpiX, dpiY, options.SizingMode, options.CustomScalePercent);

                        var bmi = new BITMAPINFOHEADER
                        {
                            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                            biWidth = page.PixelWidth,
                            biHeight = -page.PixelHeight, // top-down DIB
                            biPlanes = 1,
                            biBitCount = 32,
                            biCompression = BI_RGB
                        };

                        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                        try
                        {
                            StretchDIBits(
                                hdc,
                                destX, destY, destW, destH,
                                0, 0, page.PixelWidth, page.PixelHeight,
                                handle.AddrOfPinnedObject(),
                                ref bmi,
                                DIB_RGB_COLORS,
                                SRCCOPY);
                        }
                        finally
                        {
                            handle.Free();
                        }

                        EndPage(hdc);
                    }
                }
            }
            finally
            {
                EndDoc(hdc);
            }
        }
        finally
        {
            DeleteDC(hdc);
        }
    }

    private static (int X, int Y, int W, int H) ComputeDestinationRect(
        RenderedPrintPage page,
        int pageResX,
        int pageResY,
        int dpiX,
        int dpiY,
        PrintSizingMode sizing,
        int customScalePercent)
    {
        var naturalW = (page.WidthPoints / 72.0) * dpiX;
        var naturalH = (page.HeightPoints / 72.0) * dpiY;
        var fitScale = Math.Min(pageResX / Math.Max(1.0, naturalW), pageResY / Math.Max(1.0, naturalH));

        var scale = sizing switch
        {
            PrintSizingMode.ActualSize => 1.0,
            PrintSizingMode.ShrinkOversized => Math.Min(1.0, fitScale),
            PrintSizingMode.CustomScale => Math.Clamp(customScalePercent, 10, 400) / 100.0,
            _ => fitScale
        };

        var w = Math.Max(1, (int)Math.Round(naturalW * scale));
        var h = Math.Max(1, (int)Math.Round(naturalH * scale));
        var x = (pageResX - w) / 2;
        var y = (pageResY - h) / 2;
        return (x, y, w, h);
    }

    public static byte[] ConvertToGrayscale(byte[] bgra)
    {
        var dst = new byte[bgra.Length];
        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            var gray = (byte)Math.Clamp((int)(0.114 * bgra[i] + 0.587 * bgra[i + 1] + 0.299 * bgra[i + 2]), 0, 255);
            dst[i] = gray;
            dst[i + 1] = gray;
            dst[i + 2] = gray;
            dst[i + 3] = bgra[i + 3];
        }
        return dst;
    }

    public static string PrintPdfFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException($"PDF file not found for printing: '{filePath}'.", filePath);
        }

        if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
        {
            var psi = new ProcessStartInfo
            {
                FileName = "lpr",
                UseShellExecute = false
            };
            psi.ArgumentList.Add(filePath);
            Process.Start(psi);
            return "Sent to system print queue (lpr).";
        }

        var fallbackPsi = new ProcessStartInfo
        {
            FileName = filePath,
            UseShellExecute = true
        };
        Process.Start(fallbackPsi);
        return "Opened in system PDF viewer for printing.";
    }
}
