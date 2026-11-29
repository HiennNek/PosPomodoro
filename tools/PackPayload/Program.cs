using System.IO.Compression;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: PackPayload <publish-dir> <output.zip>");
    return 1;
}

var source = Path.GetFullPath(args[0]);
var output = Path.GetFullPath(args[1]);

if (!File.Exists(Path.Combine(source, "Agent", "PosturePomodoro.Agent.exe")) ||
    !File.Exists(Path.Combine(source, "Guardian", "PosturePomodoro.Guardian.exe")))
{
    Console.Error.WriteLine("Publish the Agent and Guardian before packing the payload.");
    return 1;
}

Directory.CreateDirectory(Path.GetDirectoryName(output)!);
if (File.Exists(output))
{
    File.Delete(output);
}

using var archive = ZipFile.Open(output, ZipArchiveMode.Create);

var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".pdb", ".lib" };
var count = 0;
foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
{
    if (skipped.Contains(Path.GetExtension(file)))
    {
        continue;
    }

    var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
    archive.CreateEntryFromFile(file, relative, CompressionLevel.Optimal);
    count++;
}

var root = Directory.GetParent(Directory.GetParent(source)!.FullName)!.FullName;
var readme = Path.Combine(root, "README.md");
if (File.Exists(readme))
{
    archive.CreateEntryFromFile(readme, "README.md", CompressionLevel.Optimal);
}

Console.WriteLine($"Packed {count} files into {output}");
return 0;
