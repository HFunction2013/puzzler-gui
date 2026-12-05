using System.Runtime.InteropServices;
using System.Text;
using PuzzlerGui.Models;

namespace PuzzlerGui.Services;

/// <summary>
/// Loads the Rust solver as a platform-native shared library and calls its C ABI.
/// </summary>
internal static class PuzzlerNative
{
    private static readonly object Sync = new();
    private static nint _library;
    private static SolveDelegate? _solve;
    private static ValidateDelegate? _validate;
    private static FreeStringDelegate? _freeString;

    [StructLayout(LayoutKind.Sequential)]
    private struct FfiResult
    {
        public int Status;
        public nint Json;
        public nint Error;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate FfiResult SolveDelegate(
        nint yaml,
        ulong maxSolutions,
        ulong nodeLimit,
        double timeLimitSeconds,
        int dedupe,
        int compressJson);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate FfiResult ValidateDelegate(nint yaml);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeStringDelegate(nint ptr);

    public static bool IsAvailable => TryLoad();

    public static (int Status, string? Json, string? Error) Solve(
        PuzzleDocument document,
        SolveParameters parameters,
        CancellationToken cancellationToken)
    {
        EnsureLoaded();
        return InvokeNative(document, parameters, solve: true, cancellationToken);
    }

    public static (bool Valid, string? Message) Validate(PuzzleDocument document)
    {
        EnsureLoaded();
        var yaml = MarshalYaml(PuzzleYaml.Save(document));
        try
        {
            FfiResult result;
            cancellationToken.ThrowIfCancellationRequested();
            result = _validate!.Invoke(yaml);
            var message = ReadString(result.Error);
            return (result.Status == 0, message);
        }
        finally
        {
            Marshal.FreeHGlobal(yaml);
        }
    }

    private static void EnsureLoaded()
    {
        if (!TryLoad())
        {
            throw new InvalidOperationException("The native puzzler library was not found.");
        }
    }

    private static bool TryLoad()
    {
        lock (Sync)
        {
            if (_library != nint.Zero)
            {
                return true;
            }

            var path = FindLibrary();
            if (path is null)
            {
                return false;
            }

            if (!NativeLibrary.TryLoad(path, out _library))
            {
                _library = nint.Zero;
                return false;
            }

            _solve = Marshal.GetDelegateForFunctionPointer<SolveDelegate>(
                NativeLibrary.GetExport(_library, "puzzler_solve"));
            _validate = Marshal.GetDelegateForFunctionPointer<ValidateDelegate>(
                NativeLibrary.GetExport(_library, "puzzler_validate"));
            _freeString = Marshal.GetDelegateForFunctionPointer<FreeStringDelegate>(
                NativeLibrary.GetExport(_library, "puzzler_free_string"));
            return true;
        }
    }

    private static string? FindLibrary()
    {
        var names = OperatingSystem.IsWindows()
            ? new[] { "puzzler.dll" }
            : OperatingSystem.IsMacOS()
                ? new[] { "libpuzzler.dylib" }
                : new[] { "libpuzzler.so" };

        foreach (var name in names)
        {
            var beside = Path.Combine(AppContext.BaseDirectory, name);
            if (File.Exists(beside))
            {
                return beside;
            }
        }

        var configured = Environment.GetEnvironmentVariable("PUZZLER_PATH");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(configured));
            if (parent is not null)
            {
                foreach (var name in names)
                {
                    var candidate = Path.Combine(parent, name);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        if (path is null)
        {
            return null;
        }

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                try
                {
                    var candidate = Path.Combine(directory.Trim(), name);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                    // Ignore malformed PATH entries.
                }
            }
        }

        return null;
    }

    private static (int Status, string? Json, string? Error) InvokeNative(
        PuzzleDocument document,
        SolveParameters parameters,
        bool solve,
        CancellationToken cancellationToken)
    {
        var yaml = MarshalYaml(PuzzleYaml.Save(document));
        try
        {
            FfiResult result;
            cancellationToken.ThrowIfCancellationRequested();
            if (solve)
            {
                result = _solve!.Invoke(
                    yaml,
                    (ulong)(parameters.MaxSolutions ?? 0),
                    (ulong)(parameters.NodeLimit ?? 0),
                    parameters.TimeLimitSeconds ?? 0,
                    parameters.Dedupe ? 1 : 0,
                    parameters.CompressJson ? 1 : 0);
            }
            else
            {
                result = _validate!.Invoke(yaml);
            }

            var json = ReadString(result.Json);
            var error = ReadString(result.Error);
            return (result.Status, json, error);
        }
        finally
        {
            Marshal.FreeHGlobal(yaml);
        }
    }

    private static nint MarshalYaml(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var pointer = Marshal.AllocHGlobal(bytes.Length + 1);
        try
        {
            Marshal.Copy(bytes, 0, pointer, bytes.Length);
            Marshal.WriteByte(pointer + bytes.Length, 0);
            return pointer;
        }
        catch
        {
            Marshal.FreeHGlobal(pointer);
            throw;
        }
    }

    private static string? ReadString(nint pointer)
    {
        if (pointer == nint.Zero)
        {
            return null;
        }

        try
        {
            var length = 0;
            while (Marshal.ReadByte(pointer + length) != 0)
            {
                length++;
            }

            var bytes = new byte[length];
            Marshal.Copy(pointer, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            _freeString?.Invoke(pointer);
        }
    }
}
