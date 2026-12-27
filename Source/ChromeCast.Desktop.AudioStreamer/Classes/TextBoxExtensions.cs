using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ChromeCast.Desktop.AudioStreamer.Classes
{
    public static class TextBoxExtensions
    {
        private const int WM_SETREDRAW = 0x000B;
        private const int EM_LINESCROLL = 0x00B6;
        private const int EM_GETFIRSTVISIBLELINE = 0x00CE;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// Append text, and only scroll to the new text when the end of the text was visible.
        /// </summary>
        public static void AppendTextAndKeepPosition(this TextBox textBox, string text)
        {
            var bottom = new Point(1, textBox.ClientSize.Height - 1);
            var lastVisibleLine = textBox.GetLineFromCharIndex(textBox.GetCharIndexFromPosition(bottom));
            if (textBox.GetLineFromCharIndex(textBox.TextLength) - lastVisibleLine <= 1)
            {
                textBox.AppendText(text);
                return;
            }

            var firstVisibleLine = FirstVisibleLine(textBox);
            var selectionStart = textBox.SelectionStart;
            var selectionLength = textBox.SelectionLength;
            SendMessage(textBox.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            try
            {
                textBox.AppendText(text);
                textBox.Select(selectionStart, selectionLength);
                SendMessage(textBox.Handle, EM_LINESCROLL, IntPtr.Zero, new IntPtr(firstVisibleLine - FirstVisibleLine(textBox)));
            }
            finally
            {
                SendMessage(textBox.Handle, WM_SETREDRAW, new IntPtr(1), IntPtr.Zero);
                textBox.Invalidate();
            }
        }

        private static int FirstVisibleLine(TextBox textBox)
        {
            return (int)SendMessage(textBox.Handle, EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
