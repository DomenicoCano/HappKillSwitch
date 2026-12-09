using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace HappKillSwitch
{
    internal static class NativeMethods
    {
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const int SW_RESTORE = 9;

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool QueryFullProcessImageName(
            IntPtr hProcess,
            int dwFlags,
            StringBuilder lpExeName,
            ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        public static string TryGetProcessPath(Process process)
        {
            if (process == null)
            {
                return null;
            }

            IntPtr handle = IntPtr.Zero;
            try
            {
                handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, process.Id);
                if (handle != IntPtr.Zero)
                {
                    StringBuilder sb = new StringBuilder(1024);
                    int capacity = sb.Capacity;
                    if (QueryFullProcessImageName(handle, 0, sb, ref capacity))
                    {
                        return sb.ToString();
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (handle != IntPtr.Zero)
                {
                    CloseHandle(handle);
                }
            }

            try
            {
                return process.MainModule != null ? process.MainModule.FileName : null;
            }
            catch
            {
                return null;
            }
        }

        public static bool IsRunningAsAdmin()
        {
            try
            {
                WindowsIdentity identity = WindowsIdentity.GetCurrent();
                if (identity == null)
                {
                    return false;
                }
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        public static Bitmap CreatePlaceholderAppBitmap(Color bgColor, string letter)
        {
            Bitmap bmp = new Bitmap(20, 20, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush br = new SolidBrush(bgColor))
                {
                    g.FillEllipse(br, 1, 1, 18, 18);
                }
                using (Font f = new Font("Segoe UI", 8.5f, FontStyle.Bold))
                using (StringFormat sf = new StringFormat())
                using (SolidBrush fg = new SolidBrush(Color.White))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString(letter ?? "?", f, fg, new RectangleF(0, 0, 20, 20), sf);
                }
            }
            return bmp;
        }

        private static readonly System.Reflection.MethodInfo GetStateMethod =
            typeof(Control).GetMethod("GetState", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        private static bool IsSelfVisible(Control ctrl)
        {
            if (ctrl == null)
            {
                return false;
            }
            if (GetStateMethod != null)
            {
                try
                {
                    return (bool)GetStateMethod.Invoke(ctrl, new object[] { 2 });
                }
                catch
                {
                }
            }
            return true;
        }

        private static void StyleSelfVisibleButtons(Control ctrl, Form rootForm)
        {
            if (ctrl == null)
            {
                return;
            }
            if (ctrl != rootForm && !IsSelfVisible(ctrl))
            {
                return;
            }
            Button btn = ctrl as Button;
            if (btn != null)
            {
                btn.FlatStyle = FlatStyle.Flat;
                btn.FlatAppearance.BorderColor = Color.FromArgb(190, 200, 214);
                if (btn.BackColor == SystemColors.Control || btn.BackColor == Color.Empty)
                {
                    btn.BackColor = Color.FromArgb(248, 250, 252);
                }
            }
            for (int i = 0; i < ctrl.Controls.Count; i++)
            {
                StyleSelfVisibleButtons(ctrl.Controls[i], rootForm);
            }
        }

        private static void PaintComboOverlays(Graphics g, Control ctrl, Form rootForm, int borderX, int topY)
        {
            if (ctrl == null)
            {
                return;
            }
            if (ctrl != rootForm && !IsSelfVisible(ctrl))
            {
                return;
            }

            ComboBox cb = ctrl as ComboBox;
            if (cb != null)
            {
                int cx = 0;
                int cy = 0;
                Control cur = cb;
                while (cur != null && cur != rootForm)
                {
                    cx += cur.Left;
                    cy += cur.Top;
                    cur = cur.Parent;
                }
                int bx = borderX + cx;
                int by = topY + cy;
                int innerW = Math.Max(10, cb.Width - 21);
                int innerH = Math.Max(10, cb.Height - 4);
                g.FillRectangle(Brushes.White, new Rectangle(bx + 2, by + 2, innerW, innerH));
                TextRenderer.DrawText(
                    g,
                    cb.Text ?? string.Empty,
                    cb.Font,
                    new Rectangle(bx + 6, by + 1, Math.Max(10, cb.Width - 26), Math.Max(10, cb.Height - 2)),
                    Color.FromArgb(30, 41, 59),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }

            for (int i = 0; i < ctrl.Controls.Count; i++)
            {
                PaintComboOverlays(g, ctrl.Controls[i], rootForm, borderX, topY);
            }
        }

        private static void CreateSelfVisibleHandles(Control ctrl, Form rootForm)
        {
            if (ctrl == null)
            {
                return;
            }
            if (ctrl != rootForm && !IsSelfVisible(ctrl))
            {
                return;
            }
            IntPtr h = ctrl.Handle;
            for (int i = 0; i < ctrl.Controls.Count; i++)
            {
                CreateSelfVisibleHandles(ctrl.Controls[i], rootForm);
            }
        }

        public static void SaveFormScreenshot(Form form, string outPath, int maxWidth)
        {
            form.ShowInTaskbar = false;
            StyleSelfVisibleButtons(form, form);
            form.CreateControl();
            CreateSelfVisibleHandles(form, form);
            form.PerformLayout();

            int fullW = Math.Max(1, form.Width);
            int fullH = Math.Max(1, form.Height);

            Bitmap raw = new Bitmap(fullW, fullH, PixelFormat.Format32bppArgb);
            form.DrawToBitmap(raw, new Rectangle(0, 0, fullW, fullH));

            int borderX = Math.Max(0, (form.Width - form.ClientSize.Width) / 2);
            int topY = Math.Max(0, form.Height - form.ClientSize.Height - borderX);
            using (Graphics gOverlay = Graphics.FromImage(raw))
            {
                PaintComboOverlays(gOverlay, form, form, borderX, topY);
            }

            Bitmap finalBmp = raw;
            if (maxWidth > 0 && raw.Width > maxWidth)
            {
                int newH = (int)Math.Round(raw.Height * (maxWidth / (double)raw.Width));
                finalBmp = new Bitmap(maxWidth, newH, PixelFormat.Format32bppArgb);
                using (Graphics gScale = Graphics.FromImage(finalBmp))
                {
                    gScale.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    gScale.SmoothingMode = SmoothingMode.HighQuality;
                    gScale.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    gScale.DrawImage(raw, new Rectangle(0, 0, maxWidth, newH));
                }
                raw.Dispose();
            }

            string dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            finalBmp.Save(outPath, ImageFormat.Png);
            finalBmp.Dispose();
        }
    }
}
