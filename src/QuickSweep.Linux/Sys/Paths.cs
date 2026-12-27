using QuickSweep.Native;

namespace QuickSweep.Core
{
    /// <summary>
    /// $XDG_STATE_HOME/quicksweep (settings, sessions, log) and $XDG_RUNTIME_DIR/quicksweep (socket, a copy of gaming.json).
    /// QUICKSWEEP_DATA moves both (tests). Folders are 0700 and files 0600.
    /// </summary>
    public static class Paths
    {
        static readonly List<string> Notes = new();

        public static string Data { get; private set; } = "";
        public static string Runtime { get; private set; } = "";
        public static string Public => Path.Combine(Data, "public");
        /// <summary>The second copy of gaming.json, in the runtime folder.</summary>
        public static string RuntimeGamingFile => Path.Combine(Runtime, "gaming.json");
        /// <summary>Set when the state folder cannot be used: state is then neither read nor written.</summary>
        public static string? Refused { get; private set; }
        public static bool Writable => Refused == null;
        public static bool IsCustom { get; private set; }
        public static string File(string name) => Path.Combine(Data, name);

        public const string RootSentence = "Quick Sweep does not run as root: start it as your normal user, without sudo.";

        /// <summary>The sentence to print before quitting when this process is root, otherwise null.</summary>
        public static string? RootRefusal() => RootRefusal(LinuxFs.getuid(), LinuxFs.geteuid());
        internal static string? RootRefusal(uint uid, uint euid) => uid == 0 || euid == 0 ? RootSentence : null;

        /// <summary>A line for the log once it exists (the log needs the paths first).</summary>
        public static void AddNote(string note) { lock (Notes) Notes.Add(note); }

        /// <summary>Messages produced while the paths were resolved.</summary>
        public static List<string> TakeNotes()
        {
            lock (Notes) { var l = Notes.ToList(); Notes.Clear(); return l; }
        }

        internal readonly record struct Resolution(string Data, string Runtime, bool Custom, string? Refused);

        /// <summary>The XDG rule: a value that is not a full path does not count.</summary>
        internal static string? Absolute(string? value) => value is { Length: > 0 } && value[0] == '/' ? Trim(value) : null;

        static string Trim(string p) => p.TrimEnd('/') is { Length: > 0 } t ? t : "/";

        /// <summary>HOME, or the account database when the variable is missing or not a full path.</summary>
        internal static string? HomeFrom(Func<string, string?> env, Func<string?> passwdHome)
            => Absolute(env("HOME")) ?? Absolute(passwdHome());

        /// <summary>The decision, apart from its effects so it can be tested.</summary>
        internal static Resolution ResolveFor(Func<string, string?> env, Func<string?> passwdHome)
        {
            if (env("QUICKSWEEP_DATA") is { Length: > 0 } custom)
                return Absolute(custom) is { } c ? new(c, c, true, null)
                    : new("", "", true, "QUICKSWEEP_DATA is set but is not a full path: " + custom);
            var home = HomeFrom(env, passwdHome);
            var state = Absolute(env("XDG_STATE_HOME")) ?? (home == null ? null : Path.Combine(home, ".local", "state"));
            if (state == null) return new("", "", false, "no home folder: HOME is not set and the account has none");
            var data = Path.Combine(state, "quicksweep");
            var runtime = Absolute(env("XDG_RUNTIME_DIR"));
            return new(data, runtime != null ? Path.Combine(runtime, "quicksweep") : Path.Combine(data, "run"), false, null);
        }

        /// <summary>Makes the folder (0700) and checks that it is a real folder of this user. Null when it is fine.</summary>
        internal static string? Prepare(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                int fd = LinuxFs.Open(dir, LinuxFs.O_RDONLY | LinuxFs.O_DIRECTORY | LinuxFs.O_NOFOLLOW);
                if (fd < 0) return $"{dir}: {LinuxFs.Explain(fd)}";
                try
                {
                    if (LinuxFs.StatFd(fd, out var st) != 0) return dir + " cannot be inspected";
                    if (st.Uid != LinuxFs.geteuid()) return dir + " belongs to another user";
                    if ((st.Mode & 0x1FF) != 0x1C0) LinuxFs.Chmod(fd, 0x1C0 /* 0700 */);
                    return null;
                }
                finally { LinuxFs.Close(fd); }
            }
            catch (Exception e) { return $"{dir}: {e.Message}"; }
        }

        static Paths()
        {
            try
            {
                // never write anything as root: it would leave root-owned files in the user's folders
                if (RootRefusal() is { } root) { Refused = root; return; }
                var uid = LinuxFs.geteuid();
                var r = ResolveFor(Environment.GetEnvironmentVariable, () => LinuxFs.PasswdHome(uid));
                Data = r.Data; Runtime = r.Runtime; IsCustom = r.Custom; Refused = r.Refused;
                if (Refused != null) return;
                Refused = Prepare(Data) ?? Prepare(Public);
                if (Refused != null) return;
                if (Prepare(Runtime) is { } why)
                {
                    Notes.Add("runtime folder not usable, using the state folder instead: " + why);
                    Runtime = Path.Combine(Data, "run");
                    Prepare(Runtime);
                }
            }
            catch (Exception e) { Refused ??= "could not prepare the state folder: " + e.Message; }
        }
    }

    public static class StateFolder
    {
        /// <summary>There is no usable state folder, so the reason goes to standard error (the session journal keeps it).</summary>
        public static void NoteRefusal(string text)
        {
            try { Console.Error.WriteLine("quicksweep: " + text); } catch { }
        }
    }
}
