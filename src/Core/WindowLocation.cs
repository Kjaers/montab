using Montab.Config;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Threading;
using Wdk = Windows.Wdk;

namespace Montab.Core;

/// <summary>
/// Where the file a window shows lives (row menu → Open directory). Windows has no general
/// "document of this window", so each kind of program is asked in the way it can answer:
/// <list type="bullet">
/// <item>VS Code (and its forks): the project folder from VS Code's own list of open folders,
/// picked by the project name in the title; the active file inside it, if it can be found.</item>
/// <item>A full path in the title (Sublime Text, Notepad++, consoles…).</item>
/// <item>Office: the documents open in the running object table, by the name in the title.</item>
/// <item>The file the program was started with (its command line).</item>
/// </list>
/// The result is a file (open its folder with it selected) or a folder (open it); null: unknown.
/// </summary>
internal static unsafe class WindowLocation
{
    /// <summary>
    /// The file or folder behind <paramref name="item"/>. <paramref name="thorough"/>: may take a
    /// moment (searches a project for the active file); otherwise only cheap checks, enough to
    /// tell whether there is an answer at all.
    /// </summary>
    public static string? Find(WindowItem item, bool thorough)
    {
        try
        {
            string exe = item.ExeName.ToLowerInvariant();
            if (VsCodeDataFolder(exe, item.Hwnd) is { } dataFolder)
                return VsCode(item.Title, dataFolder, thorough);
            if (PathInTitle(item.Title) is { } titlePath)
                return titlePath;
            if (OfficeApps.Contains(exe) && OpenDocument(item.Title) is { } document)
                return document;
            return StartedWith(item.Hwnd);
        }
        catch (Exception)
        {
            return null; // a file system or COM hiccup: just not known
        }
    }

    // ---- VS Code ----

    /// <summary>
    /// VS Code-like editors and the folder under %APPDATA% where each keeps its state.
    /// A portable install keeps it in "data\user-data" next to the exe instead.
    /// </summary>
    static string? VsCodeDataFolder(string exe, HWND hwnd)
    {
        string? name = exe switch
        {
            "code" => "Code",
            "code - insiders" => "Code - Insiders",
            "vscodium" => "VSCodium",
            "cursor" => "Cursor",
            "windsurf" => "Windsurf",
            _ => null,
        };
        if (name is null)
            return null;
        string exePath = IconLoader.GetProcessImagePath(hwnd);
        if (exePath.Length > 0)
        {
            string portable = Path.Combine(Path.GetDirectoryName(exePath)!, "data", "user-data");
            if (Directory.Exists(portable))
                return portable;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), name);
    }

    /// <summary>
    /// VS Code's default title is "[● ]file - project - [profile - ]Visual Studio Code". The project
    /// part is matched against the folders and workspaces VS Code lists as open; then the
    /// active file is looked for inside it.
    /// </summary>
    static string? VsCode(string title, string dataFolder, bool thorough)
    {
        string storage = Path.Combine(dataFolder, "User", "globalStorage", "storage.json");
        if (!File.Exists(storage))
            return null;
        string json = File.ReadAllText(storage);

        // Folders VS Code has open: the hot-exit backup list, kept current as windows open and
        // close. The window state saved at the last close is the fallback (older versions).
        string[] parts = title.TrimStart('\u25CF', ' ').Split(" - ");
        foreach (string section in (ReadOnlySpan<string>)["backupWorkspaces", "windowsState"])
        {
            var roots = new List<string>();
            string text = Section(json, section);
            foreach (string key in (ReadOnlySpan<string>)["folderUri", "folder", "configURIPath"])
                foreach (string uri in StringValues(text, key))
                    if (FileUriToPath(uri) is { } path && !roots.Contains(path, StringComparer.OrdinalIgnoreCase))
                        roots.Add(path);

            // Rightmost part that names an open project; the last part is the app name
            for (int i = parts.Length - 2; i >= 0; i--)
            {
                var matches = roots.Where(r => string.Equals(RootName(r), parts[i], StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count == 0)
                    continue;
                string? file = i > 0 ? string.Join(" - ", parts, 0, i) : null;
                return Project(matches, file, thorough);
            }
        }
        return null;
    }

    /// <summary>The text of the object or array value of top-level-or-nested property <paramref name="key"/>; "" if absent.</summary>
    static string Section(string json, string key)
    {
        int at = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
        if (at < 0)
            return "";
        int open = json.IndexOfAny(['{', '['], at);
        if (open < 0)
            return "";
        int depth = 0;
        bool inString = false;
        for (int i = open; i < json.Length; i++)
        {
            char c = json[i];
            if (inString)
            {
                if (c == '\\')
                    i++;
                else if (c == '"')
                    inString = false;
            }
            else if (c == '"')
                inString = true;
            else if (c is '{' or '[')
                depth++;
            else if (c is '}' or ']' && --depth == 0)
                return json[open..(i + 1)];
        }
        return "";
    }

    /// <summary>What VS Code calls an open folder or workspace in its title.</summary>
    static string RootName(string path)
    {
        if (!path.EndsWith(".code-workspace", StringComparison.OrdinalIgnoreCase)
            && !IsUntitledWorkspace(path))
            return Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } name ? name : path;
        string workspace = IsUntitledWorkspace(path) ? "Untitled" : Path.GetFileNameWithoutExtension(path);
        return workspace + " (Workspace)";
    }

    static bool IsUntitledWorkspace(string path) =>
        string.Equals(Path.GetFileName(path), "workspace.json", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The project (<paramref name="matches"/>: one folder or workspace, or several of the same
    /// name): the active file if it is found in exactly one of their folders, else the first
    /// folder of a single match. Same-named projects whose file isn't found: unknown.
    /// Without <paramref name="thorough"/> the search runs only when needed to tell same-named ones apart.
    /// </summary>
    static string? Project(List<string> matches, string? file, bool thorough)
    {
        var folders = new List<string>();
        foreach (string match in matches)
        {
            if (match.EndsWith(".code-workspace", StringComparison.OrdinalIgnoreCase) || IsUntitledWorkspace(match))
                folders.AddRange(WorkspaceFolders(match));
            else
                folders.Add(match);
        }
        folders = folders.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if ((thorough || matches.Count > 1) && file is not null && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
        {
            string? found = null;
            int hits = 0;
            foreach (string folder in folders)
            {
                foreach (string hit in FindFile(folder, file))
                {
                    found = hit;
                    if (++hits > 1)
                        break;
                }
                if (hits > 1)
                    break;
            }
            if (hits == 1)
                return found;
        }

        if (matches.Count > 1)
            return null;
        // A workspace whose folders are all gone: its file
        return folders.Count > 0 ? folders[0] : File.Exists(matches[0]) ? matches[0] : null;
    }

    /// <summary>The folders of a workspace file: "path" (relative to the file, or absolute) or "uri".</summary>
    static IEnumerable<string> WorkspaceFolders(string workspaceFile)
    {
        if (!File.Exists(workspaceFile))
            yield break;
        string json = File.ReadAllText(workspaceFile);
        string baseDir = Path.GetDirectoryName(workspaceFile)!;
        foreach (string path in StringValues(json, "path"))
        {
            string full = Path.IsPathFullyQualified(path) ? path : Path.Combine(baseDir, path);
            yield return Path.GetFullPath(full.Replace('/', '\\')).TrimEnd('\\');
        }
        foreach (string uri in StringValues(json, "uri"))
            if (FileUriToPath(uri) is { } path)
                yield return path;
    }

    /// <summary>Folders a file search skips: tool output, dependencies, version control.</summary>
    static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "dist", "build", "out", "target", "__pycache__", "venv", "packages",
    };

    const int SearchMaxFolders = 5000;
    const int SearchMaxMilliseconds = 400;

    /// <summary>
    /// Files named <paramref name="name"/> under <paramref name="root"/>, nearest first. Bounded in
    /// folders and time; dot-folders, hidden folders and links are not entered.
    /// </summary>
    static IEnumerable<string> FindFile(string root, string name)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };
        long deadline = Environment.TickCount64 + SearchMaxMilliseconds;
        var queue = new Queue<string>();
        queue.Enqueue(root);
        int seen = 0;
        while (queue.Count > 0 && seen++ < SearchMaxFolders && Environment.TickCount64 < deadline)
        {
            string folder = queue.Dequeue();
            string candidate = Path.Combine(folder, name);
            if (File.Exists(candidate))
                yield return candidate;
            string[] subfolders;
            try
            {
                subfolders = Directory.GetDirectories(folder, "*", options);
            }
            catch (Exception)
            {
                continue;
            }
            foreach (string sub in subfolders)
            {
                string leaf = Path.GetFileName(sub);
                if (!leaf.StartsWith('.') && !SkippedFolders.Contains(leaf))
                    queue.Enqueue(sub);
            }
        }
    }

    /// <summary>
    /// Every string value of property <paramref name="key"/>, wherever it is in the JSON text.
    /// Tolerates what a strict parse would not: VS Code's workspace files allow comments.
    /// </summary>
    static IEnumerable<string> StringValues(string json, string key)
    {
        string quoted = "\"" + key + "\"";
        int at = 0;
        while ((at = json.IndexOf(quoted, at, StringComparison.Ordinal)) >= 0)
        {
            int pos = at + quoted.Length;
            at = pos;
            while (pos < json.Length && char.IsWhiteSpace(json[pos]))
                pos++;
            if (pos >= json.Length || json[pos] != ':')
                continue;
            pos++;
            while (pos < json.Length && char.IsWhiteSpace(json[pos]))
                pos++;
            if (pos >= json.Length || json[pos] != '"')
                continue;
            string? value = null;
            try
            {
                var reader = new JsonReader(json.AsSpan(pos));
                value = reader.ReadString();
            }
            catch (FormatException)
            {
            }
            if (value is not null)
                yield return value;
        }
    }

    /// <summary>"file:///d%3A/repos/x" → "d:\repos\x"; "file://server/share/x" → "\\server\share\x". Other schemes (remote, WSL): null.</summary>
    static string? FileUriToPath(string uri)
    {
        const string Scheme = "file://";
        if (!uri.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
            return null;
        string rest = Uri.UnescapeDataString(uri[Scheme.Length..]).Replace('/', '\\');
        string path = rest.StartsWith('\\') ? rest[1..] : @"\\" + rest; // "/d:/x" is local; "server/x" is a share
        if (path.Length == 2 && path[1] == ':')
            path += '\\';
        return path.Length > 3 ? path.TrimEnd('\\') : path;
    }

    // ---- a path in the title ----

    /// <summary>
    /// The longest existing file or folder at an absolute path ("C:\…") in the title. The path
    /// may be followed by more text ("C:\x\a.txt - Notepad++"), so it is cut back at spaces until it
    /// exists. Network paths are skipped: checking an unreachable share can hang.
    /// </summary>
    static string? PathInTitle(string title)
    {
        for (int start = 0; start + 2 < title.Length; start++)
        {
            if (!char.IsAsciiLetter(title[start]) || title[start + 1] != ':' || title[start + 2] != '\\'
                || (start > 0 && char.IsLetterOrDigit(title[start - 1])))
                continue;

            int end = start + 3;
            while (end < title.Length && title[end] is not ('*' or '?' or '"' or '<' or '>' or '|' or '\r' or '\n')
                && !(title[end] == ':' && end > start + 1))
                end++;

            // Try the whole run, then shorter at each space, longest first
            string run = title[start..end].TrimEnd();
            for (int attempts = 0; attempts < 12 && run.Length >= 3; attempts++)
            {
                string candidate = run.TrimEnd(' ', '•', '-', '–', '—', '·');
                if (candidate.Length >= 3 && (File.Exists(candidate) || Directory.Exists(candidate)))
                    return candidate;
                int space = run.LastIndexOf(' ');
                if (space < 3)
                    break;
                run = run[..space];
            }
            start = end;
        }
        return null;
    }

    // ---- Office ----

    static readonly HashSet<string> OfficeApps = new(StringComparer.Ordinal)
    {
        "winword", "excel", "powerpnt", "visio", "winproj", "msaccess", "mspub",
    };

    /// <summary>
    /// Office registers each open document in the running object table under its path. The
    /// one this window shows is the one whose name starts the title ("Report.docx - Word", or
    /// "Report - Word" with extensions hidden). Documents opened from the web (OneDrive,
    /// SharePoint) are listed by URL and have no folder here.
    /// </summary>
    static string? OpenDocument(string title)
    {
        string? best = null;
        int bestLength = 0;
        foreach (string path in RunningDocuments())
        {
            string name = Path.GetFileName(path);
            string bare = Path.GetFileNameWithoutExtension(path);
            int length = StartsWithName(title, name) ? name.Length
                : StartsWithName(title, bare) ? bare.Length
                : 0;
            if (length > bestLength && File.Exists(path))
            {
                best = path;
                bestLength = length;
            }
        }
        return best;
    }

    /// <summary>The title begins with <paramref name="name"/> as a whole (not just a prefix of a longer word).</summary>
    static bool StartsWithName(string title, string name) =>
        name.Length > 0 && title.StartsWith(name, StringComparison.OrdinalIgnoreCase)
        && (title.Length == name.Length || !char.IsLetterOrDigit(title[name.Length]) && title[name.Length] != '.');

    /// <summary>Local file paths registered in the running object table.</summary>
    static List<string> RunningDocuments()
    {
        var paths = new List<string>();
        IRunningObjectTable* table = null;
        IEnumMoniker* monikers = null;
        IBindCtx* context = null;
        try
        {
            if (PInvoke.GetRunningObjectTable(0, &table).Failed || PInvoke.CreateBindCtx(0, &context).Failed)
                return paths;
            table->EnumRunning(&monikers);
            if (monikers is null)
                return paths;
            IMoniker* moniker;
            uint fetched;
            while (monikers->Next(1, &moniker, &fetched) == HRESULT.S_OK && fetched == 1)
            {
                PWSTR name = default;
                try
                {
                    moniker->GetDisplayName(context, null, &name);
                    string text = name.ToString();
                    if (text.Length > 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && text[2] == '\\')
                        paths.Add(text);
                }
                catch (Exception)
                {
                }
                finally
                {
                    if (name.Value is not null)
                        PInvoke.CoTaskMemFree(name.Value);
                    moniker->Release();
                }
            }
            return paths;
        }
        catch (Exception)
        {
            return paths;
        }
        finally
        {
            if (monikers is not null)
                monikers->Release();
            if (context is not null)
                context->Release();
            if (table is not null)
                table->Release();
        }
    }

    // ---- the command line ----

    /// <summary>
    /// The last argument the window's process was started with that is an existing file or
    /// folder given by full path: "notepad.exe C:\x\a.txt". Switches, relative paths and
    /// paths inside the program's own folder (its resources) don't count.
    /// </summary>
    static string? StartedWith(HWND hwnd)
    {
        uint pid;
        PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        if (pid == 0)
            return null;
        string? commandLine = CommandLine(pid);
        if (string.IsNullOrEmpty(commandLine))
            return null;

        string exeFolder = Path.GetDirectoryName(IconLoader.GetProcessImagePath(hwnd)) ?? "";
        int count;
        PWSTR* args = PInvoke.CommandLineToArgv(commandLine, out count);
        if (args is null)
            return null;
        try
        {
            for (int i = count - 1; i >= 1; i--)
            {
                string arg = args[i].ToString();
                if (arg.Length < 3 || arg[0] is '-' or '/' || !Path.IsPathFullyQualified(arg) || arg.StartsWith(@"\\"))
                    continue;
                if (exeFolder.Length > 0 && arg.StartsWith(exeFolder + "\\", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (File.Exists(arg) || Directory.Exists(arg))
                    return arg;
            }
            return null;
        }
        finally
        {
            PInvoke.LocalFree((HLOCAL)args);
        }
    }

    /// <summary>A process's command line (Windows 8.1+); null if it can't be read.</summary>
    static string? CommandLine(uint pid)
    {
        HANDLE process = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == default)
            return null;
        try
        {
            // UNICODE_STRING { ushort Length; ushort MaximumLength; char* Buffer; } then the text
            var buffer = new byte[64 * 1024];
            fixed (byte* data = buffer)
            {
                uint returned = 0;
                var status = Wdk.PInvoke.NtQueryInformationProcess(process,
                    Wdk.System.Threading.PROCESSINFOCLASS.ProcessCommandLineInformation,
                    data, (uint)buffer.Length, &returned);
                if (status.Value < 0)
                    return null;
                int bytes = *(ushort*)data;
                char* text = *(char**)(data + IntPtr.Size);
                if (text is null || bytes == 0)
                    return null;
                return new string(text, 0, bytes / 2);
            }
        }
        finally
        {
            PInvoke.CloseHandle(process);
        }
    }
}
