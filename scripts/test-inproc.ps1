# Runs the Core unit tests in-process. Use this when Smart App Control blocks
# the unsigned `dotnet test` host (0x800711C7). On normal machines `dotnet test`
# is still the preferred path.
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"

dotnet build "$root\tools\TestRunner\PosturePomodoro.TestRunner.csproj" -v q
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$dir = Get-ChildItem (Join-Path $root 'tools\TestRunner\bin') -Recurse -Filter 'PosturePomodoro.TestRunner.dll' |
    Where-Object { $_.FullName -notmatch '\\obj\\' } |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if (-not $dir) {
    throw 'TestRunner output was not found. Build tools\TestRunner first.'
}

$dir = $dir.DirectoryName
$context = [System.Runtime.Loader.AssemblyLoadContext]::new('PosturePomodoro.Tests')

# A C# resolver is used instead of a PowerShell scriptblock: Argon2 resolves
# its native companion on a worker thread, where scriptblocks have no runspace.
Add-Type -TypeDefinition @'
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

public sealed class PostureTestResolver
{
    private readonly string _directory;

    public PostureTestResolver(string directory)
    {
        _directory = directory;
    }

    public Assembly Resolve(AssemblyLoadContext context, AssemblyName name)
    {
        var path = Path.Combine(_directory, name.Name + ".dll");
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = new MemoryStream(File.ReadAllBytes(path));
        return context.LoadFromStream(stream);
    }
}
'@ -Language CSharp

$resolver = [PostureTestResolver]::new($dir)
$method = [PostureTestResolver].GetMethod('Resolve')
$delegate = [System.Delegate]::CreateDelegate(
    [System.Func[System.Runtime.Loader.AssemblyLoadContext, System.Reflection.AssemblyName, System.Reflection.Assembly]],
    $resolver,
    $method)
$context.add_Resolving($delegate)

$bytes = [System.IO.File]::ReadAllBytes((Join-Path $dir 'PosturePomodoro.TestRunner.dll'))
$assembly = $context.LoadFromStream([System.IO.MemoryStream]::new($bytes))
$result = $assembly.EntryPoint.Invoke($null, @())
exit [int]$result
