using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Registry;

namespace Montab.App;

/// <summary>Start with Windows via the current user's classic Run key.</summary>
internal static unsafe class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "montab";

    /// <summary>The Run command for the exe that is running now.</summary>
    static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool IsEnabled() => Read() is not null;

    public static void Toggle()
    {
        if (IsEnabled())
        {
            fixed (char* key = RunKey, name = ValueName)
                PInvoke.RegDeleteKeyValue(HKEY.HKEY_CURRENT_USER, key, name);
        }
        else
        {
            Write(Command);
        }
    }

    /// <summary>
    /// At startup: if montab is set to start with Windows but the entry points at another
    /// exe (montab was moved, or a new version was saved somewhere else), point it at this
    /// one, so the next sign-in starts the copy actually in use.
    /// </summary>
    public static void Refresh()
    {
        if (Read() is { } current && !string.Equals(current, Command, StringComparison.OrdinalIgnoreCase))
            Write(Command);
    }

    /// <summary>The Run entry's command, or null if there is none.</summary>
    static string? Read()
    {
        char* buffer = stackalloc char[1024];
        uint size = 1024 * sizeof(char);
        fixed (char* key = RunKey, name = ValueName)
        {
            var result = PInvoke.RegGetValue(
                HKEY.HKEY_CURRENT_USER, key, name,
                REG_ROUTINE_FLAGS.RRF_RT_REG_SZ | REG_ROUTINE_FLAGS.RRF_RT_REG_EXPAND_SZ | REG_ROUTINE_FLAGS.RRF_NOEXPAND,
                null, buffer, &size);
            if (result == WIN32_ERROR.ERROR_MORE_DATA)
                return ""; // there is an entry, just a very long one
            if (result != WIN32_ERROR.ERROR_SUCCESS)
                return null;
        }
        int length = (int)(size / sizeof(char));
        while (length > 0 && buffer[length - 1] == '\0')
            length--;
        return new string(buffer, 0, length);
    }

    static void Write(string command)
    {
        fixed (char* key = RunKey, name = ValueName, data = command)
        {
            PInvoke.RegSetKeyValue(
                HKEY.HKEY_CURRENT_USER, key, name, (uint)REG_VALUE_TYPE.REG_SZ,
                data, (uint)((command.Length + 1) * sizeof(char)));
        }
    }
}
