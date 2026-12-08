using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace Montab.Config;

/// <summary>
/// A small UTF-8 text file read whole, straight through Win32: FileStream,
/// StreamReader and the BCL encoding tables aren't needed for one settings file.
/// </summary>
internal static unsafe class TextFile
{
    // The settings file is a few hundred bytes; anything bigger is certainly not ours
    const long MaxBytes = 1 << 20;

    /// <summary>The file's text; null: no file, or it can't be read.</summary>
    public static char[]? Read(string path)
    {
        HANDLE file;
        fixed (char* p = path)
        {
            file = PInvoke.CreateFile(
                p, (uint)GENERIC_ACCESS_RIGHTS.GENERIC_READ, FILE_SHARE_MODE.FILE_SHARE_READ, null,
                FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL, default);
        }
        if (file == HANDLE.INVALID_HANDLE_VALUE)
            return null;

        byte[]? bytes = null;
        long size;
        if (PInvoke.GetFileSizeEx(file, &size) && size <= MaxBytes)
        {
            bytes = new byte[size];
            uint read = 0;
            fixed (byte* b = bytes)
            {
                if (!PInvoke.ReadFile(file, b, (uint)size, &read, null) || read != size)
                    bytes = null;
            }
        }
        PInvoke.CloseHandle(file);
        if (bytes is null)
            return null;

        // The UTF-8 mark (BOM) isn't part of the text
        int skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        int byteCount = bytes.Length - skip;
        if (byteCount == 0)
            return [];

        fixed (byte* b = &bytes[skip])
        {
            int charCount = PInvoke.MultiByteToWideChar(PInvoke.CP_UTF8, 0, (PCSTR)b, byteCount, null, 0);
            var chars = new char[charCount];
            fixed (char* c = chars)
                PInvoke.MultiByteToWideChar(PInvoke.CP_UTF8, 0, (PCSTR)b, byteCount, c, charCount);
            return chars;
        }
    }

    /// <summary>
    /// Overwrites the file with the text (UTF-8, no BOM); false: the write failed.
    /// Crash-safe: the text goes to "&lt;path&gt;.tmp", is flushed to disk, and only then
    /// replaces the file in one atomic rename — a crash or power cut mid-save leaves either
    /// the old file or the new one, never a half-written one.
    /// </summary>
    public static bool Write(string path, string text)
    {
        byte[] bytes;
        fixed (char* c = text)
        {
            int byteCount = PInvoke.WideCharToMultiByte(PInvoke.CP_UTF8, 0, (PCWSTR)c, text.Length, default, 0, default, null);
            bytes = new byte[byteCount];
            fixed (byte* b = bytes)
                PInvoke.WideCharToMultiByte(PInvoke.CP_UTF8, 0, (PCWSTR)c, text.Length, (PSTR)b, byteCount, default, null);
        }

        string temp = path + ".tmp";
        HANDLE file;
        fixed (char* p = temp)
        {
            file = PInvoke.CreateFile(
                p, (uint)GENERIC_ACCESS_RIGHTS.GENERIC_WRITE, FILE_SHARE_MODE.FILE_SHARE_NONE, null,
                FILE_CREATION_DISPOSITION.CREATE_ALWAYS, FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL, default);
        }
        if (file == HANDLE.INVALID_HANDLE_VALUE)
            return false;

        uint written = 0;
        bool ok;
        fixed (byte* b = bytes)
            ok = PInvoke.WriteFile(file, b, (uint)bytes.Length, &written, null) && written == bytes.Length;
        // On disk before the swap, so the rename can never expose unwritten data
        ok = ok && PInvoke.FlushFileBuffers(file);
        PInvoke.CloseHandle(file);

        ok = ok && PInvoke.MoveFileEx(temp, path,
            MOVE_FILE_FLAGS.MOVEFILE_REPLACE_EXISTING | MOVE_FILE_FLAGS.MOVEFILE_WRITE_THROUGH);
        if (!ok)
            PInvoke.DeleteFile(temp); // don't leave a stray .tmp behind
        return ok;
    }
}
