using System;
using System.Collections.Generic;
using System.Globalization;

namespace Hardware.Info.Linux
{
    /// <summary>
    /// One device from <c>/proc/bus/input/devices</c>.
    /// </summary>
    internal class InputDevice
    {
        public string Name = string.Empty;

        /// <summary>Sysfs path without <c>/sys</c>, e.g. <c>/devices/pci0000:00/.../input/input15</c>. It has no links.</summary>
        public string Sysfs = string.Empty;

        public List<string> Handlers = new List<string>();

        /// <summary>The key bitmap from the <c>B: KEY=</c> line, as bits; empty if the device has no keys.</summary>
        public bool[] Keys = Array.Empty<bool>();

        /// <summary>The relative axes from the <c>B: REL=</c> line.</summary>
        public bool[] RelativeAxes = Array.Empty<bool>();

        /// <summary>The absolute axes from the <c>B: ABS=</c> line.</summary>
        public bool[] AbsoluteAxes = Array.Empty<bool>();

        public bool HasKey(int code) => code < Keys.Length && Keys[code];

        public bool HasRelativeAxis(int code) => code < RelativeAxes.Length && RelativeAxes[code];

        public bool HasAbsoluteAxis(int code) => code < AbsoluteAxes.Length && AbsoluteAxes[code];
    }

    /// <summary>
    /// Parses <c>/proc/bus/input/devices</c> and classifies the devices by their handlers and key bitmap,
    /// using the event codes from the kernel's public header <c>input-event-codes.h</c>.
    /// </summary>
    internal static class InputDevices
    {
        /// <param name="text">The content of <c>/proc/bus/input/devices</c>.</param>
        /// <param name="wordBits">The size of the kernel's <c>long</c> in bits (64 or 32): the bitmap is printed in words of this size, highest word first.</param>
        public static List<InputDevice> Parse(string text, int wordBits)
        {
            List<InputDevice> devices = new List<InputDevice>();
            InputDevice? device = null;

            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');

                if (line.Trim().Length == 0)
                {
                    device = null;
                    continue;
                }

                if (device == null)
                {
                    device = new InputDevice();
                    devices.Add(device);
                }

                if (line.StartsWith("N: Name=", StringComparison.Ordinal))
                {
                    device.Name = line.Substring("N: Name=".Length).Trim().Trim('"');
                }
                else if (line.StartsWith("S: Sysfs=", StringComparison.Ordinal))
                {
                    device.Sysfs = line.Substring("S: Sysfs=".Length).Trim();
                }
                else if (line.StartsWith("H: Handlers=", StringComparison.Ordinal))
                {
                    device.Handlers.AddRange(line.Substring("H: Handlers=".Length).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
                }
                else if (line.StartsWith("B: KEY=", StringComparison.Ordinal))
                {
                    device.Keys = ParseBitmap(line.Substring("B: KEY=".Length), wordBits);
                }
                else if (line.StartsWith("B: REL=", StringComparison.Ordinal))
                {
                    device.RelativeAxes = ParseBitmap(line.Substring("B: REL=".Length), wordBits);
                }
                else if (line.StartsWith("B: ABS=", StringComparison.Ordinal))
                {
                    device.AbsoluteAxes = ParseBitmap(line.Substring("B: ABS=".Length), wordBits);
                }
            }

            return devices;
        }

        /// <summary>
        /// Turns a bitmap printed as hex words, highest word first (e.g. <c>1f0000 0 0 0 0</c>), into bits.
        /// </summary>
        public static bool[] ParseBitmap(string text, int wordBits)
        {
            string[] words = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            bool[] bits = new bool[words.Length * wordBits];

            for (int i = 0; i < words.Length; i++)
            {
                if (!ulong.TryParse(words[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong word))
                    continue;

                int offset = (words.Length - 1 - i) * wordBits;

                for (int bit = 0; bit < wordBits; bit++)
                {
                    if ((word & (1UL << bit)) != 0)
                        bits[offset + bit] = true;
                }
            }

            return bits;
        }

        // KEY_Q..KEY_P, KEY_A..KEY_L, KEY_Z..KEY_M
        private static readonly int[] LetterKeys = { 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 30, 31, 32, 33, 34, 35, 36, 37, 38, 44, 45, 46, 47, 48, 49, 50 };

        // KEY_F1..KEY_F10, KEY_F11, KEY_F12, KEY_F13..KEY_F24
        private static readonly int[] FunctionKeys = { 59, 60, 61, 62, 63, 64, 65, 66, 67, 68, 87, 88, 183, 184, 185, 186, 187, 188, 189, 190, 191, 192, 193, 194 };

        // BTN_LEFT..BTN_TASK
        private const int FirstMouseButton = 0x110;
        private const int LastMouseButton = 0x117;

        private const int BtnLeft = 0x110;
        private const int BtnToolPen = 0x140;
        private const int BtnToolFinger = 0x145;
        private const int BtnTouch = 0x14a;

        // REL_X, REL_Y and ABS_X, ABS_Y
        private const int AxisX = 0;
        private const int AxisY = 1;

        /// <summary>
        /// A keyboard has every letter key. Power and sleep buttons and media remotes have keys too, but no letters.
        /// The handlers aren't needed: the <c>kbd</c> handler only exists with the virtual terminal driver.
        /// </summary>
        public static bool IsKeyboard(InputDevice device)
        {
            foreach (int key in LetterKeys)
            {
                if (!device.HasKey(key))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// A mouse (or touchpad) has a <c>mouseN</c> handler from the mousedev driver. Without mousedev, a device counts as a mouse
        /// if it moves along X and Y and has a left button, or if it is a touchpad or touchscreen: absolute X and Y with a finger or touch, and no pen.
        /// </summary>
        public static bool IsMouse(InputDevice device)
        {
            foreach (string handler in device.Handlers)
            {
                if (handler.Length > 5 && handler.StartsWith("mouse", StringComparison.Ordinal) && char.IsDigit(handler[5]))
                    return true;
            }

            if (device.HasRelativeAxis(AxisX) && device.HasRelativeAxis(AxisY) && device.HasKey(BtnLeft))
                return true;

            return device.HasAbsoluteAxis(AxisX) && device.HasAbsoluteAxis(AxisY)
                && (device.HasKey(BtnToolFinger) || device.HasKey(BtnTouch))
                && !device.HasKey(BtnToolPen);
        }

        public static ushort CountFunctionKeys(InputDevice device)
        {
            ushort count = 0;

            foreach (int key in FunctionKeys)
            {
                if (device.HasKey(key))
                    count++;
            }

            return count;
        }

        public static byte CountMouseButtons(InputDevice device)
        {
            byte count = 0;

            for (int key = FirstMouseButton; key <= LastMouseButton; key++)
            {
                if (device.HasKey(key))
                    count++;
            }

            return count;
        }
    }
}
