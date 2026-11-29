using System.Runtime.InteropServices;

namespace Sloperator.Platform.Linux;

/// <summary>The few libc calls the backend needs: files, ioctl, poll, pipes and signals.</summary>
internal static unsafe partial class Libc
{
    private const string Lib = "libc";

    public const int O_RDONLY = 0, O_WRONLY = 1, O_RDWR = 2, O_NONBLOCK = 0x800, O_CLOEXEC = 0x80000;
    public const short POLLIN = 0x1;
    public const int EINTR = 4, EAGAIN = 11, EACCES = 13;
    public const int SIGCONT = 18, SIGSTOP = 19;

    [LibraryImport(Lib, EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int Open(string path, int flags);

    [LibraryImport(Lib, EntryPoint = "close")]
    public static partial int Close(int fd);

    [LibraryImport(Lib, EntryPoint = "read", SetLastError = true)]
    public static partial nint Read(int fd, void* buffer, nint count);

    [LibraryImport(Lib, EntryPoint = "write", SetLastError = true)]
    public static partial nint Write(int fd, void* buffer, nint count);

    [LibraryImport(Lib, EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(int fd, nuint request, nint arg);

    [LibraryImport(Lib, EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(int fd, nuint request, void* arg);

    [LibraryImport(Lib, EntryPoint = "poll", SetLastError = true)]
    public static partial int Poll(PollFd* fds, nuint count, int timeoutMs);

    [LibraryImport(Lib, EntryPoint = "pipe2", SetLastError = true)]
    public static partial int Pipe2(int* fds, int flags);

    [LibraryImport(Lib, EntryPoint = "kill", SetLastError = true)]
    public static partial int Kill(int pid, int signal);

    [LibraryImport(Lib, EntryPoint = "access", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int Access(string path, int mode);

    public const int R_OK = 4, W_OK = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    // ---- ioctl request numbers (asm-generic: dir << 30 | size << 16 | type << 8 | nr) -------------

    private const uint IocWrite = 1, IocRead = 2;

    public static nuint Io(char type, uint nr) => (nuint)(((uint)type << 8) | nr);

    public static nuint Iow(char type, uint nr, int size) => (nuint)((IocWrite << 30) | ((uint)size << 16) | ((uint)type << 8) | nr);

    public static nuint Ior(char type, uint nr, int size) => (nuint)((IocRead << 30) | ((uint)size << 16) | ((uint)type << 8) | nr);
}

/// <summary>Linux input event codes (linux/input-event-codes.h) and the evdev/uinput structures.</summary>
internal static class InputCodes
{
    public const ushort EV_SYN = 0, EV_KEY = 1, EV_REL = 2, EV_ABS = 3;
    public const ushort SYN_REPORT = 0;
    public const ushort REL_X = 0, REL_Y = 1, REL_HWHEEL = 6, REL_WHEEL = 8;
    public const ushort ABS_X = 0, ABS_Y = 1;
    public const ushort BTN_LEFT = 0x110, BTN_RIGHT = 0x111, BTN_MIDDLE = 0x112;
    public const ushort KEY_PAUSE = 119, KEY_LEFTSHIFT = 42, KEY_RIGHTSHIFT = 54, KEY_A = 30, KEY_MAX = 0x2ff;
    public const ushort BUS_VIRTUAL = 0x06;

    /// <summary>struct input_event on 64-bit Linux: a timeval (two longs), type, code, value.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct InputEvent
    {
        public long Seconds;
        public long Microseconds;
        public ushort Type;
        public ushort Code;
        public int Value;
    }

    public static readonly int InputEventSize = Marshal.SizeOf<InputEvent>();

    /// <summary>struct uinput_setup: an input_id, an 80-byte name and ff_effects_max.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct UinputSetup
    {
        public ushort BusType;
        public ushort Vendor;
        public ushort Product;
        public ushort Version;
        public fixed byte Name[80];
        public uint FfEffectsMax;
    }

    /// <summary>struct uinput_abs_setup: the axis and its input_absinfo.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct UinputAbsSetup
    {
        public ushort Code;
        public int Value;
        public int Minimum;
        public int Maximum;
        public int Fuzz;
        public int Flat;
        public int Resolution;
    }

    public static readonly nuint UI_DEV_CREATE = Libc.Io('U', 1);
    public static readonly nuint UI_DEV_DESTROY = Libc.Io('U', 2);
    public static readonly nuint UI_DEV_SETUP = Libc.Iow('U', 3, Marshal.SizeOf<UinputSetup>());
    public static readonly nuint UI_ABS_SETUP = Libc.Iow('U', 4, Marshal.SizeOf<UinputAbsSetup>());
    public static readonly nuint UI_SET_EVBIT = Libc.Iow('U', 100, sizeof(int));
    public static readonly nuint UI_SET_KEYBIT = Libc.Iow('U', 101, sizeof(int));
    public static readonly nuint UI_SET_RELBIT = Libc.Iow('U', 102, sizeof(int));
    public static readonly nuint UI_SET_ABSBIT = Libc.Iow('U', 103, sizeof(int));

    public static readonly nuint EVIOCGRAB = Libc.Iow('E', 0x90, sizeof(int));

    public static nuint EVIOCGNAME(int length) => Libc.Ior('E', 0x06, length);

    public static nuint EVIOCGBIT(int type, int length) => Libc.Ior('E', (uint)(0x20 + type), length);
}
