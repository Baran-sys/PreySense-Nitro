using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace PreySense.Core.Hardware;

/// <summary>
/// Loads official signed PawnIO modules (IntelMSR.bin, AMDFamily17.bin) via PawnIOLib.dll
/// when PawnIO is installed on the host.
/// </summary>
public sealed unsafe class PawnIoModule : IDisposable
{
    private static readonly Lazy<Library?> Shared = new(Library.TryLoad);

    private readonly Library _library;
    private nint _handle;

    private PawnIoModule(Library library, nint handle)
    {
        _library = library;
        _handle = handle;
    }

    public static bool IsLibraryAvailable => Shared.Value is not null;

    public static PawnIoModule? TryOpen(string moduleName, out string? error)
    {
        error = null;
        if (Shared.Value is not { } library)
        {
            error = "PawnIO is not installed.";
            return null;
        }

        string resourceName = $"PreySense.Core.Resources.PawnIO.{moduleName}.bin";
        using Stream? stream = typeof(PawnIoModule).Assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            error = $"Embedded PawnIO module '{moduleName}' was not found.";
            return null;
        }

        byte[] blob = new byte[stream.Length];
        stream.ReadExactly(blob);

        nint handle;
        int hr = library.Open(&handle);
        if (hr < 0)
        {
            error = $"pawnio_open failed (0x{hr:X8}).";
            return null;
        }

        fixed (byte* data = blob)
            hr = library.Load(handle, data, (nuint)blob.Length);

        if (hr < 0)
        {
            library.Close(handle);
            error = $"pawnio_load({moduleName}) failed (0x{hr:X8}).";
            return null;
        }

        return new PawnIoModule(library, handle);
    }

    public ulong? Call(string function, ulong argument)
    {
        if (_handle == 0)
            return null;

        Span<byte> name = stackalloc byte[function.Length + 1];
        Encoding.ASCII.GetBytes(function, name);
        name[^1] = 0;

        ulong output;
        nuint written;
        int hr;
        fixed (byte* fn = name)
            hr = _library.Execute(_handle, fn, &argument, 1, &output, 1, &written);

        return hr >= 0 && written == 1 ? output : null;
    }

    public void Dispose()
    {
        if (_handle == 0)
            return;

        _library.Close(_handle);
        _handle = 0;
    }

    private sealed class Library
    {
        public readonly delegate* unmanaged[Stdcall]<nint*, int> Open;
        public readonly delegate* unmanaged[Stdcall]<nint, byte*, nuint, int> Load;
        public readonly delegate* unmanaged[Stdcall]<nint, byte*, ulong*, nuint, ulong*, nuint, nuint*, int> Execute;
        public readonly delegate* unmanaged[Stdcall]<nint, int> Close;

        private Library(nint module)
        {
            Open = (delegate* unmanaged[Stdcall]<nint*, int>)NativeLibrary.GetExport(module, "pawnio_open");
            Load = (delegate* unmanaged[Stdcall]<nint, byte*, nuint, int>)NativeLibrary.GetExport(module, "pawnio_load");
            Execute = (delegate* unmanaged[Stdcall]<nint, byte*, ulong*, nuint, ulong*, nuint, nuint*, int>)NativeLibrary.GetExport(module, "pawnio_execute");
            Close = (delegate* unmanaged[Stdcall]<nint, int>)NativeLibrary.GetExport(module, "pawnio_close");
        }

        public static Library? TryLoad()
        {
            string? dir = InstallDirectory();
            if (dir is null || !NativeLibrary.TryLoad(Path.Combine(dir, "PawnIOLib.dll"), out nint module))
                return null;

            try
            {
                return new Library(module);
            }
            catch (EntryPointNotFoundException)
            {
                NativeLibrary.Free(module);
                return null;
            }
        }

        private static string? InstallDirectory()
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
                return key?.GetValue("InstallLocation") is string location && File.Exists(Path.Combine(location, "PawnIOLib.dll"))
                    ? location
                    : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
