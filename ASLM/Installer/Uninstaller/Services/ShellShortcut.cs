// Copyright NEXTGGTECH. Apache License 2.0.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace ASLM.Installer.Uninstaller
{
    /// <summary>
    /// Balances COM initialization on the thread that reads shortcuts or shows the dialog.
    /// </summary>
    internal sealed class ComApartment : IDisposable
    {
        /// <summary>
        /// Requests a single-threaded apartment for the dialog thread.
        /// </summary>
        private const uint ApartmentThreaded = 2;

        /// <summary>
        /// Indicates that the calling thread already has a different COM apartment.
        /// </summary>
        private const int ChangedMode = unchecked((int)0x80010106);

        /// <summary>
        /// Records whether this scope owns a COM initialization to balance.
        /// </summary>
        private bool _initialized;

        /// <summary>
        /// Enters an STA or uses the apartment already initialized by the caller.
        /// </summary>
        public ComApartment()
        {
            var result = CoInitializeEx(0, ApartmentThreaded);
            if (result != ChangedMode)
            {
                Marshal.ThrowExceptionForHR(result);
                _initialized = true;
            }
        }

        /// <summary>
        /// Releases this scope's COM initialization on the calling thread.
        /// </summary>
        public void Dispose()
        {
            if (_initialized)
            {
                _initialized = false;
                CoUninitialize();
            }
        }

        /// <summary>
        /// Initializes COM on the calling thread.
        /// </summary>
        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoInitializeEx(nint reserved, uint apartment);

        /// <summary>
        /// Balances one successful call to CoInitializeEx.
        /// </summary>
        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern void CoUninitialize();
    }

    /// <summary>
    /// Reads the target of an existing Windows shortcut through the Shell Link object.
    /// </summary>
    internal static class ShellShortcut
    {
        /// <summary>
        /// Activates the in-process implementation of the Shell Link class.
        /// </summary>
        private const uint InProcessServer = 1;

        /// <summary>
        /// Identifies the Shell Link class that opens existing .lnk files.
        /// </summary>
        private static readonly Guid ShellLinkClassId = new("00021401-0000-0000-C000-000000000046");

        /// <summary>
        /// Identifies IUnknown, which is used to wrap the object before querying its typed interfaces.
        /// </summary>
        private static readonly Guid UnknownInterfaceId = new("00000000-0000-0000-C000-000000000046");

        /// <summary>
        /// Wraps Shell Link instances through the generated COM projections.
        /// </summary>
        private static readonly StrategyBasedComWrappers ComWrappers = new();

        /// <summary>
        /// Returns the stored target of a shortcut opened read-only, or null when the target cannot be read.
        /// </summary>
        public static unsafe string? ReadTarget(string shortcutPath)
        {
            if (CoCreateInstance(ShellLinkClassId, 0, InProcessServer, UnknownInterfaceId, out var instance) < 0)
            {
                return null;
            }

            // Read the target directly. Resolving a moved link can search for and change the target.
            object? wrapper = null;
            try
            {
                wrapper = ComWrappers.GetOrCreateObjectForComInstance(instance, CreateObjectFlags.UniqueInstance);
                var file = (IShellLinkFile)wrapper;
                if (file.Load(shortcutPath, 0) < 0)
                {
                    return null;
                }

                var link = (IShellLinkTarget)wrapper;
                var buffer = new char[32768];
                fixed (char* path = buffer)
                {
                    if (link.GetPath(path, buffer.Length, 0, 0) != 0)
                    {
                        return null;
                    }
                }

                var length = buffer.AsSpan().IndexOf('\0');
                return length > 0 ? new string(buffer, 0, length) : null;
            }
            finally
            {
                (wrapper as ComObject)?.FinalRelease();
                Marshal.Release(instance);
            }
        }

        /// <summary>
        /// Creates a native Shell Link object and returns one owned interface reference.
        /// </summary>
        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoCreateInstance(
            in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);
    }

    /// <summary>
    /// Projects the first IShellLinkW method, which retrieves a target path.
    /// </summary>
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal unsafe partial interface IShellLinkTarget
    {
        /// <summary>
        /// Fills the path buffer and returns an HRESULT indicating whether a target was found.
        /// </summary>
        [PreserveSig]
        int GetPath(char* path, int capacity, nint findData, uint flags);
    }

    /// <summary>
    /// Projects the IPersistFile methods through Load, in native vtable order.
    /// </summary>
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper, StringMarshalling = StringMarshalling.Utf16)]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    internal partial interface IShellLinkFile
    {
        /// <summary>
        /// Returns the persistent class identifier through the inherited IPersist method.
        /// </summary>
        [PreserveSig]
        int GetClassId(out Guid classId);

        /// <summary>
        /// Reports whether the object has changed since its last save.
        /// </summary>
        [PreserveSig]
        int IsDirty();

        /// <summary>
        /// Loads an existing file with the requested storage mode and returns its HRESULT.
        /// </summary>
        [PreserveSig]
        int Load(string fileName, uint mode);
    }
}
