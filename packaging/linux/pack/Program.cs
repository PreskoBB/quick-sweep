using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

// pack <folder> <out.tar.gz>: the folder, under its own name, with 0755 for programs and folders and 0644 for the rest,
// plus <out.tar.gz>.sha256 in the format of sha256sum.
if (args.Length != 2) { Console.Error.WriteLine("usage: pack <folder> <out.tar.gz>"); return 2; }
var source = new DirectoryInfo(Path.GetFullPath(args[0]));
var target = Path.GetFullPath(args[1]);
var everything = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 };

const UnixFileMode Plain = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
const UnixFileMode Program = Plain | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

var programs = new List<string>();
using (var file = File.Create(target))
using (var gzip = new GZipStream(file, CompressionLevel.SmallestSize))
using (var tar = new TarWriter(gzip, TarEntryFormat.Gnu))
{
    Directory(source.Name + "/", source.LastWriteTimeUtc);
    foreach (var item in source.EnumerateFileSystemInfos("*", everything).OrderBy(i => i.FullName, StringComparer.Ordinal))
    {
        var name = source.Name + "/" + Path.GetRelativePath(source.FullName, item.FullName).Replace('\\', '/');
        if (item is DirectoryInfo) { Directory(name + "/", item.LastWriteTimeUtc); continue; }

        var content = File.ReadAllBytes(item.FullName);
        // by what the file is, not by its name: a script says so in its first line, a program or library is ELF
        bool script = content.AsSpan().StartsWith("#!"u8);
        bool program = script || content.AsSpan().StartsWith(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' });
        // A Windows checkout may have given text CRLF line ends. A script cannot run with them, anywhere; the other texts that are
        // ours are fixed too, and what is in app/ is otherwise taken as it is.
        bool ownText = !name.StartsWith(source.Name + "/app/", StringComparison.Ordinal) && (name.EndsWith(".txt") || name.EndsWith(".md") || name.EndsWith("/LICENSE"));
        if (script || ownText) content = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(content).Replace("\r\n", "\n"));
        if (program) programs.Add(name);

        tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, name)
        {
            Mode = program ? Program : Plain,
            ModificationTime = item.LastWriteTimeUtc,
            DataStream = new MemoryStream(content),
        });
    }

    void Directory(string name, DateTime time) => tar.WriteEntry(new GnuTarEntry(TarEntryType.Directory, name) { Mode = Program, ModificationTime = time });
}

string hash;
using (var packed = File.OpenRead(target)) hash = Convert.ToHexString(SHA256.HashData(packed)).ToLowerInvariant();
File.WriteAllText(target + ".sha256", $"{hash}  {Path.GetFileName(target)}\n");
foreach (var p in programs.Where(p => !p.EndsWith(".so"))) Console.WriteLine("0755  " + p);
Console.WriteLine($"{target}  ({new FileInfo(target).Length / 1048576.0:N1} MB)  sha256 {hash}");
return 0;
