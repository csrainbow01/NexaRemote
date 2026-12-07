using System.Runtime.InteropServices;
using System.Text.Json;

namespace NexaRemote.App;

internal static class RemoteInputInjector
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseMove = 0x0001;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint MouseMiddleDown = 0x0020;
    private const uint MouseMiddleUp = 0x0040;
    private const uint MouseXDown = 0x0080;
    private const uint MouseXUp = 0x0100;
    private const uint MouseWheel = 0x0800;
    private const uint MouseAbsolute = 0x8000;
    private const uint MouseXButton1 = 0x0001;
    private const uint MouseXButton2 = 0x0002;
    private const uint KeyUp = 0x0002;
    private const uint KeyExtended = 0x0001;
    private static readonly object Gate = new();
    private static readonly HashSet<ushort> PressedKeys = [];
    private static readonly HashSet<string> PressedButtons = [];

    public static void Apply(ReadOnlySpan<byte> payload)
    {
        using var document = JsonDocument.Parse(payload.ToArray());
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String ||
            type.GetString() != "input" ||
            !root.TryGetProperty("kind", out var kind) ||
            kind.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("Pesan input tidak memiliki format yang benar.");
        }

        switch (kind.GetString())
        {
            case "mouse-move":
                ApplyMouseMove(root);
                break;
            case "mouse-button":
                ApplyMouseButton(root);
                break;
            case "wheel":
                ApplyWheel(root);
                break;
            case "key":
                ApplyKey(root);
                break;
            default:
                throw new InvalidDataException("Jenis input tidak didukung.");
        }
    }

    public static void ReleaseAll()
    {
        lock (Gate)
        {
            var inputs = new List<INPUT>();
            foreach (var key in PressedKeys)
            {
                inputs.Add(CreateKeyInput(key, down: false, extended: IsExtendedKey(key)));
            }
            foreach (var button in PressedButtons)
            {
                if (TryCreateButtonInput(button, down: false, out var input))
                {
                    inputs.Add(input);
                }
            }

            PressedKeys.Clear();
            PressedButtons.Clear();
            if (inputs.Count > 0)
            {
                Send(inputs.ToArray());
            }
        }
    }

    private static void ApplyMouseMove(JsonElement root)
    {
        var (x, y) = ReadPoint(root);
        lock (Gate)
        {
            Send([CreateMouseMove(x, y)]);
        }
    }

    private static void ApplyMouseButton(JsonElement root)
    {
        if (!root.TryGetProperty("button", out var buttonElement) ||
            buttonElement.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("down", out var downElement) ||
            downElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidDataException("Pesan tombol mouse tidak lengkap.");
        }

        var button = buttonElement.GetString() ?? "";
        var down = downElement.GetBoolean();
        var hasPoint = TryReadPoint(root, out var x, out var y);
        lock (Gate)
        {
            if (!TryCreateButtonInput(button, down, out var buttonInput))
            {
                throw new InvalidDataException("Tombol mouse tidak didukung.");
            }

            Send(hasPoint
                ? [CreateMouseMove(x, y), buttonInput]
                : [buttonInput]);
            if (down)
            {
                PressedButtons.Add(button);
            }
            else
            {
                PressedButtons.Remove(button);
            }
        }
    }

    private static void ApplyWheel(JsonElement root)
    {
        if (!root.TryGetProperty("delta", out var deltaElement) ||
            deltaElement.ValueKind != JsonValueKind.Number ||
            !deltaElement.TryGetInt32(out var delta) ||
            delta is < -2400 or > 2400)
        {
            throw new InvalidDataException("Nilai scroll mouse tidak valid.");
        }

        var (x, y) = ReadPoint(root);
        lock (Gate)
        {
            Send(
            [
                CreateMouseMove(x, y),
                new INPUT
                {
                    type = InputMouse,
                    U = new InputUnion
                    {
                        mi = new MOUSEINPUT
                        {
                            mouseData = unchecked((uint)delta),
                            dwFlags = MouseWheel,
                        },
                    },
                },
            ]);
        }
    }

    private static void ApplyKey(JsonElement root)
    {
        if (!root.TryGetProperty("vk", out var vkElement) ||
            vkElement.ValueKind != JsonValueKind.Number ||
            !vkElement.TryGetInt32(out var vk) ||
            vk is < 1 or > 254 ||
            !root.TryGetProperty("down", out var downElement) ||
            downElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidDataException("Pesan tombol keyboard tidak valid.");
        }

        var extended = root.TryGetProperty("extended", out var extendedElement) &&
            extendedElement.ValueKind == JsonValueKind.True;
        var down = downElement.GetBoolean();
        var key = (ushort)vk;
        lock (Gate)
        {
            Send([CreateKeyInput(key, down, extended)]);
            if (down)
            {
                PressedKeys.Add(key);
            }
            else
            {
                PressedKeys.Remove(key);
            }
        }
    }

    private static (double X, double Y) ReadPoint(JsonElement root)
    {
        return TryReadPoint(root, out var x, out var y)
            ? (x, y)
            : throw new InvalidDataException("Koordinat input tidak valid.");
    }

    private static bool TryReadPoint(JsonElement root, out double x, out double y)
    {
        var hasX = root.TryGetProperty("x", out var xElement);
        var hasY = root.TryGetProperty("y", out var yElement);
        if (!hasX && !hasY)
        {
            x = 0;
            y = 0;
            return false;
        }

        if (!hasX || !hasY ||
            xElement.ValueKind != JsonValueKind.Number ||
            !xElement.TryGetDouble(out x) ||
            yElement.ValueKind != JsonValueKind.Number ||
            !yElement.TryGetDouble(out y))
        {
            throw new InvalidDataException("Koordinat input tidak valid.");
        }

        x = Math.Clamp(x, 0, 1);
        y = Math.Clamp(y, 0, 1);
        return true;
    }

    private static bool TryCreateButtonInput(string button, bool down, out INPUT input)
    {
        uint flags;
        uint data = 0;
        switch (button)
        {
            case "left":
                flags = down ? MouseLeftDown : MouseLeftUp;
                break;
            case "right":
                flags = down ? MouseRightDown : MouseRightUp;
                break;
            case "middle":
                flags = down ? MouseMiddleDown : MouseMiddleUp;
                break;
            case "x1":
                flags = down ? MouseXDown : MouseXUp;
                data = MouseXButton1;
                break;
            case "x2":
                flags = down ? MouseXDown : MouseXUp;
                data = MouseXButton2;
                break;
            default:
                input = default;
                return false;
        }

        input = new INPUT
        {
            type = InputMouse,
            U = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    mouseData = data,
                    dwFlags = flags,
                },
            },
        };
        return true;
    }

    private static INPUT CreateMouseMove(double x, double y) => new()
    {
        type = InputMouse,
        U = new InputUnion
        {
            mi = new MOUSEINPUT
            {
                dx = (int)Math.Round(x * 65535),
                dy = (int)Math.Round(y * 65535),
                dwFlags = MouseMove | MouseAbsolute,
            },
        },
    };

    private static INPUT CreateKeyInput(ushort vk, bool down, bool extended) => new()
    {
        type = InputKeyboard,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                dwFlags = (down ? 0u : KeyUp) | (extended ? KeyExtended : 0u),
            },
        },
    };

    private static bool IsExtendedKey(ushort vk) => vk is
        0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or
        0x2D or 0x2E or 0x5B or 0x5C or 0x5D or 0x6F or 0x90 or 0xA3 or 0xA5;

    private static void Send(INPUT[] inputs)
    {
        if (inputs.Length == 0)
        {
            return;
        }

        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
        {
            throw new InvalidOperationException(
                $"Windows menolak input (terkirim {sent} dari {inputs.Length}).");
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }
}
