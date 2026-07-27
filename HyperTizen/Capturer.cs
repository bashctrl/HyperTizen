using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using SkiaSharp;
using Tizen.Applications;
using Tizen.Applications.Notifications;
using Tizen.System;

namespace HyperTizen
{
    public static class Capturer
    {
        private static Condition _condition;

        private static bool IsTizen7OrHigher
        {
            get
            {
                string version;
                Information.TryGetValue("http://tizen.org/feature/platform.version", out version);
                if (int.Parse(version.Split('.')[0]) >= 7)
                {
                    return true;
                } else
                {
                    return false;
                }
            }
        }

        private static CapturePoint[] _capturedPoints = new CapturePoint[] {
            new CapturePoint(0.21, 0.05),
            new CapturePoint(0.45, 0.05),
            new CapturePoint(0.7, 0.05),
            new CapturePoint(0.93, 0.07),
            new CapturePoint(0.95, 0.275),
            new CapturePoint(0.95, 0.5),
            new CapturePoint(0.95, 0.8),
            new CapturePoint(0.79, 0.95),
            new CapturePoint(0.65, 0.95),
            new CapturePoint(0.35, 0.95),
            new CapturePoint(0.15, 0.95),
            new CapturePoint(0.05, 0.725),
            new CapturePoint(0.05, 0.4),
            new CapturePoint(0.05, 0.2),
            new CapturePoint(0.35, 0.5),
            new CapturePoint(0.65, 0.5)
        };
        
        [DllImport("/usr/lib/libvideoenhance.so", CallingConvention = CallingConvention.Cdecl, EntryPoint = "cs_ve_get_rgb_measure_condition")]
        private static extern int MeasureCondition(out Condition unknown);

        [DllImport("/usr/lib/libvideoenhance.so", CallingConvention = CallingConvention.Cdecl, EntryPoint = "cs_ve_set_rgb_measure_position")]
        private static extern int MeasurePosition(int i, int x, int y);

        [DllImport("/usr/lib/libvideoenhance.so", CallingConvention = CallingConvention.Cdecl, EntryPoint = "cs_ve_get_rgb_measure_pixel")]
        private static extern int MeasurePixel(int i, out Color color);

        [DllImport("/usr/lib/libvideoenhance.so", CallingConvention = CallingConvention.Cdecl, EntryPoint = "ve_get_rgb_measure_condition")]
        private static extern int MeasureCondition7(out Condition unknown);

        [DllImport("/usr/lib/libvideoenhance.so", CallingConvention = CallingConvention.Cdecl, EntryPoint = "ve_set_rgb_measure_position")]
        private static extern int MeasurePosition7(int i, int x, int y);

        [DllImport("/usr/lib/libvideoenhance.so", CallingConvention = CallingConvention.Cdecl, EntryPoint = "ve_get_rgb_measure_pixel")]
        private static extern int MeasurePixel7(int i, out Color color);

        // Tizen 9/10 (2025+ / Micro RGB) renamed these with a "ppi_" prefix.
        [DllImport("/usr/lib/libvideoenhance.so", CallingConvention = CallingConvention.Cdecl, EntryPoint = "ppi_ve_get_rgb_measure_condition")]
        private static extern int MeasureConditionPpi(out Condition unknown);

        [DllImport("/usr/lib/libvideoenhance.so", CallingConvention = CallingConvention.Cdecl, EntryPoint = "ppi_ve_set_rgb_measure_position")]
        private static extern int MeasurePositionPpi(int i, int x, int y);

        [DllImport("/usr/lib/libvideoenhance.so", CallingConvention = CallingConvention.Cdecl, EntryPoint = "ppi_ve_get_rgb_measure_pixel")]
        private static extern int MeasurePixelPpi(int i, out Color color);

        // Which set of entry points this firmware actually exports. Unsupported
        // means libvideoenhance.so loaded but exports none of the three RGB-measure
        // symbol sets we know about -> capture cannot work on this device.
        private enum VeApi { Unsupported, Legacy, V7, Ppi }
        private static readonly VeApi _api = DetectApi();

        private static VeApi DetectApi()
        {
            try
            {
                var h = NativeLibrary.Load("/usr/lib/libvideoenhance.so");
                if (NativeLibrary.TryGetExport(h, "ppi_ve_get_rgb_measure_condition", out _)) return VeApi.Ppi;
                if (NativeLibrary.TryGetExport(h, "ve_get_rgb_measure_condition", out _)) return VeApi.V7;
                if (NativeLibrary.TryGetExport(h, "cs_ve_get_rgb_measure_condition", out _)) return VeApi.Legacy;
                return VeApi.Unsupported;
            }
            catch
            {
                // Couldn't even load/probe the library. Fall back to the old
                // version heuristic rather than declaring the TV unsupported, in
                // case NativeLibrary.Load misbehaves on a firmware where the
                // P/Invoke path would still resolve.
                return IsTizen7OrHigher ? VeApi.V7 : VeApi.Legacy;
            }
        }

        // Human-readable name of the symbol set this firmware resolved to. Also
        // written to the "detectedApi" preference (readable over the config
        // websocket) so a black-frame report can be diagnosed without a debugger.
        public static string DetectedApi
        {
            get
            {
                switch (_api)
                {
                    case VeApi.Ppi: return "ppi_ve_ (Tizen 9/10)";
                    case VeApi.V7: return "ve_ (Tizen 7/8)";
                    case VeApi.Legacy: return "cs_ve_ (legacy)";
                    default: return "none (unsupported)";
                }
            }
        }

        private static int DoMeasureCondition(out Condition c)
        {
            if (_api == VeApi.Ppi) return MeasureConditionPpi(out c);
            if (_api == VeApi.V7) return MeasureCondition7(out c);
            return MeasureCondition(out c);
        }

        private static int DoMeasurePosition(int i, int x, int y)
        {
            if (_api == VeApi.Ppi) return MeasurePositionPpi(i, x, y);
            if (_api == VeApi.V7) return MeasurePosition7(i, x, y);
            return MeasurePosition(i, x, y);
        }

        private static int DoMeasurePixel(int i, out Color color)
        {
            if (_api == VeApi.Ppi) return MeasurePixelPpi(i, out color);
            if (_api == VeApi.V7) return MeasurePixel7(i, out color);
            return MeasurePixel(i, out color);
        }

        private static bool _diagPosted = false;

        private static void PostNotification(string content)
        {
            Notification notification = new Notification
            {
                Title = "HyperTizen",
                Content = content,
                Count = 1
            };
            NotificationManager.Post(notification);
        }

        public static bool GetCondition()
        {
            if (_api == VeApi.Unsupported)
            {
                // libvideoenhance.so exports none of the RGB-measure symbol sets
                // we know about, so there is nothing to call. Say so explicitly
                // instead of blindly invoking a missing entry point.
                Preference.Set("detectedApi", "none (unsupported) - no RGB-measure symbols in libvideoenhance.so");
                PostNotification("Your TV does not support the required functions for HyperTizen. (libvideoenhance.so exports no known RGB-measure symbols)");
                return false;
            }

            int res = -1;
            try
            {
                res = DoMeasureCondition(out _condition);
            } catch
            {
                Preference.Set("detectedApi", DetectedApi + " (measure call threw)");
                PostNotification("Your TV does not support the required functions for HyperTizen.");
                return false;
            }

            if (res < 0)
            {
                Preference.Set("detectedApi", DetectedApi + " (condition read returned " + res + ")");
                return false;
            }

            // Success. Record which symbol set resolved and what the panel
            // reported, so a "stream healthy but frames are black" case can be
            // told apart from a symbol mismatch without attaching a debugger.
            if (!_diagPosted)
            {
                string diag = DetectedApi + "  " + _condition.Width + "x" + _condition.Height
                    + ", pts=" + _condition.ScreenCapturePoints
                    + ", density=" + _condition.PixelDensityX + "x" + _condition.PixelDensityY;
                Preference.Set("detectedApi", diag);
                PostNotification("HyperTizen capture API: " + diag);
                _diagPosted = true;
            }
            return true;
        }

        public static void SetCapturePoints(CapturePoint[] capturePoints)
        {
            _capturedPoints = capturePoints;
        }
        
        public static Color[] GetColors()
        {
            Color[] colorData = new Color[_capturedPoints.Length];
            int[] updatedIndexes = new int[_condition.ScreenCapturePoints];

            int i = 0;
            while (i < _capturedPoints.Length)
            {
                if (_condition.ScreenCapturePoints == 0) break;
                for (int j = 0; j < _condition.ScreenCapturePoints; j++)
                {
                    updatedIndexes[j] = i;
                    int x = (int)(_capturedPoints[i].X * (double)_condition.Width) - _condition.PixelDensityX / 2;
                    int y = (int)(_capturedPoints[i].Y * (double)_condition.Height) - _condition.PixelDensityY / 2;
                    x = (x >= _condition.Width - _condition.PixelDensityX) ? _condition.Width - (_condition.PixelDensityX + 1) : x;
                    y = (y >= _condition.Height - _condition.PixelDensityY) ? (_condition.Height - _condition.PixelDensityY + 1) : y;
                    int res = DoMeasurePosition(j, x, y);

                    i++;
                    if (res < 0)
                    {
                        // This should not happen, handle it.
                    }
                }

                if (_condition.SleepMS > 0)
                {
                    Thread.Sleep(_condition.SleepMS);
                }
                int k = 0;
                while (k < _condition.ScreenCapturePoints)
                {
                    Color color;

                    int res = DoMeasurePixel(k, out color);

                    if (res < 0)
                    {
                        // This should not happen, handle it.
                    } else
                    {
                        bool invalidColorData = color.R > 1023 || color.G > 1023 || color.B > 1023;

                        if (invalidColorData)
                        {
                            // This should not happen, handle it.
                        } else
                        {
                            colorData[i - _condition.ScreenCapturePoints + k] = color;
                            k++;
                        }
                    }
                }
            }
            return colorData;
        }

        public static string ToImage(Color[] colors)
        {
            using (var image = new SKBitmap(64, 48))
            {
                for (int x = 0; x < 64; x++)
                {
                    Color color = colors[x / 16];
                    SKColor sKColor = ClampColor(color);
                    for (int y = 0; y < 4; y++)
                    {
                        image.SetPixel(x, y, sKColor);
                    }
                }

                for (int x = 0; x < 64; x++)
                {
                    Color color = colors[x / 16 + 7];
                    SKColor sKColor = ClampColor(color);
                    for (int y = 44; y < 48; y++)
                    {
                        image.SetPixel(x, y, sKColor);
                    }
                }

                for (int y = 0; y < 48; y++)
                {
                    Color color = colors[11 + y / 16];
                    SKColor sKColor = ClampColor(color);
                    for (int x = 0; x < 3; x++)
                    {
                        image.SetPixel(x, y, sKColor);
                    }
                }

                for (int y = 0; y < 48; y++)
                {
                    Color color = colors[4 + y / 16];
                    SKColor sKColor = ClampColor(color);
                    for (int x = 61; x < 64; x++)
                    {
                        image.SetPixel(x, y, sKColor);
                    }
                }

                using (var memoryStream = new MemoryStream())
                {
                    using (var data = SKImage.FromBitmap(image).Encode(SKEncodedImageFormat.Png, 100))
                    {
                        data.SaveTo(memoryStream);
                    }
                    byte[] imageBytes = memoryStream.ToArray();
                    string base64String = Convert.ToBase64String(imageBytes);
                    return base64String;
                }
            }
        }

        static SKColor ClampColor(Color color)
        {
            byte r = (byte)Math.Min(color.R, 255);
            byte g = (byte)Math.Min(color.G, 255);
            byte b = (byte)Math.Min(color.B, 255);
            return new SKColor(r, g, b);
        }
    }

    public struct Color
    {
        public int R;
        public int G;
        public int B;
    }

    public struct Condition
    {
        public int ScreenCapturePoints;

        public int PixelDensityX;

        public int PixelDensityY;

        public int SleepMS;

        public int Width;

        public int Height;
    }

    public struct CapturePoint
    {
        public CapturePoint(double x, double y) {
            this.X = x;
            this.Y = y;
        }

        public double X;
        public double Y;
    }
}
