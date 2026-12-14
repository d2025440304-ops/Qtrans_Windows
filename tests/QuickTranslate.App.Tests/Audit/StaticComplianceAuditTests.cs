using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace QuickTranslate.App.Tests.Audit;

public sealed class StaticComplianceAuditTests
{
    private static readonly string[] IgnoredDirectories =
    [
        "bin",
        "obj",
        ".git",
        ".vs",
    ];

    private static readonly string[] SensitiveIdentifiers =
    [
        "inputText",
        "resultText",
        "translatedText",
        "clipboardText",
        "apiKey",
        "secret",
        "Authorization",
    ];

    [Fact]
    public void Src_ContainsZeroKeyboardHookAPIs()
    {
        var root = FindRepositoryRoot();
        var srcDir = Path.Combine(root, "src");
        var files = EnumerateProjectFiles(srcDir, ".cs", ".xaml", ".txt", ".manifest", ".csproj");

        var violations = new List<string>();
        foreach (var file in files)
        {
            var content = File.ReadAllText(file);
            if (content.Contains("WH_KEYBOARD_LL", StringComparison.Ordinal) ||
                content.Contains("SetWindowsHookEx", StringComparison.Ordinal))
            {
                violations.Add(Path.GetRelativePath(root, file));
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Src_ContainsZeroPersistentClipboardFormatListener()
    {
        var root = FindRepositoryRoot();
        var srcDir = Path.Combine(root, "src");
        var files = EnumerateProjectFiles(srcDir, ".cs", ".xaml", ".txt", ".manifest", ".csproj");

        var violations = new List<string>();
        foreach (var file in files)
        {
            var content = File.ReadAllText(file);
            if (content.Contains("AddClipboardFormatListener", StringComparison.Ordinal))
            {
                violations.Add(Path.GetRelativePath(root, file));
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Src_ContainsZeroAllowsTransparencyTrue_AndMainWindowSetsFalse()
    {
        var root = FindRepositoryRoot();
        var srcDir = Path.Combine(root, "src");
        var files = EnumerateProjectFiles(srcDir, ".cs", ".xaml");

        var regex = new Regex(@"AllowsTransparency\s*=\s*""True""", RegexOptions.IgnoreCase);
        var violations = new List<string>();
        foreach (var file in files)
        {
            var content = File.ReadAllText(file);
            if (regex.IsMatch(content))
            {
                violations.Add(Path.GetRelativePath(root, file));
            }
        }

        Assert.Empty(violations);

        var mainWindowXaml = Path.Combine(root, "src", "QuickTranslate.App", "Views", "MainWindow.xaml");
        Assert.True(File.Exists(mainWindowXaml), $"Missing {mainWindowXaml}");
        var mainWindowContent = File.ReadAllText(mainWindowXaml);
        Assert.Matches(@"AllowsTransparency\s*=\s*""False""", mainWindowContent);
    }

    [Fact]
    public void HybridSpeechService_DoesNotWriteTempFilesToDisk()
    {
        var root = FindRepositoryRoot();
        var speechFile = Path.Combine(root, "src", "QuickTranslate.App", "Platform", "HybridSpeechService.cs");
        Assert.True(File.Exists(speechFile), $"Missing {speechFile}");

        var content = File.ReadAllText(speechFile);
        Assert.DoesNotContain("GetTempPath", content, StringComparison.Ordinal);
        Assert.DoesNotContain("GetTempFileName", content, StringComparison.Ordinal);
        Assert.DoesNotContain("File.WriteAllBytes", content, StringComparison.Ordinal);
        Assert.DoesNotContain("File.Create", content, StringComparison.Ordinal);
        Assert.DoesNotContain("new FileStream", content, StringComparison.Ordinal);
    }

    [Fact]
    public void AppManifest_DeclaresPerMonitorV2AndAsInvokerNoUiAccess()
    {
        var root = FindRepositoryRoot();
        var manifestPath = Path.Combine(root, "src", "QuickTranslate.App", "app.manifest");
        Assert.True(File.Exists(manifestPath), $"Missing {manifestPath}");

        var doc = XDocument.Load(manifestPath);
        var dpiElement = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "dpiAwareness");
        Assert.NotNull(dpiElement);
        Assert.Contains("PerMonitorV2", dpiElement.Value, StringComparison.Ordinal);

        var execLevel = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "requestedExecutionLevel");
        Assert.NotNull(execLevel);
        Assert.Equal("asInvoker", execLevel.Attribute("level")?.Value);
        Assert.Equal("false", execLevel.Attribute("uiAccess")?.Value);
    }

    [Fact]
    public void AllProjectsUnderSrcAndTests_EnableTreatWarningsAsErrors()
    {
        var root = FindRepositoryRoot();
        var srcProjects = EnumerateProjectFiles(Path.Combine(root, "src"), ".csproj");
        var testProjects = EnumerateProjectFiles(Path.Combine(root, "tests"), ".csproj");
        var allProjects = srcProjects.Concat(testProjects).ToList();

        Assert.True(allProjects.Count >= 5, $"Expected at least 5 csproj files, found {allProjects.Count}");

        var violations = new List<string>();
        foreach (var project in allProjects)
        {
            var doc = XDocument.Load(project);
            var treatWarnings = doc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "TreatWarningsAsErrors");
            if (treatWarnings is null ||
                !string.Equals(treatWarnings.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add(Path.GetRelativePath(root, project));
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void CoreAndAppCoreProjects_HaveZeroPlatformDependencies()
    {
        var root = FindRepositoryRoot();
        var coreDirs = new[]
        {
            ("src/QuickTranslate.Core/QuickTranslate.Core.csproj", "src/QuickTranslate.Core"),
            ("src/QuickTranslate.App.Core/QuickTranslate.App.Core.csproj", "src/QuickTranslate.App.Core"),
        };

        var csprojViolations = new List<string>();
        var codeViolations = new List<string>();

        foreach (var (csprojRel, dirRel) in coreDirs)
        {
            var csprojPath = Path.Combine(root, csprojRel);
            Assert.True(File.Exists(csprojPath), $"Missing {csprojPath}");

            var csprojContent = File.ReadAllText(csprojPath);
            if (csprojContent.Contains("UseWPF", StringComparison.OrdinalIgnoreCase) ||
                csprojContent.Contains("UseWindowsForms", StringComparison.OrdinalIgnoreCase) ||
                csprojContent.Contains("net8.0-windows", StringComparison.OrdinalIgnoreCase) ||
                csprojContent.Contains("CsWin32", StringComparison.OrdinalIgnoreCase))
            {
                csprojViolations.Add(csprojRel);
            }

            var csFiles = EnumerateProjectFiles(Path.Combine(root, dirRel), ".cs");
            foreach (var csFile in csFiles)
            {
                var content = File.ReadAllText(csFile);
                if (Regex.IsMatch(content, @"\busing\s+System\.Windows\b") ||
                    Regex.IsMatch(content, @"\busing\s+Microsoft\.Win32\b") ||
                    content.Contains("DllImport", StringComparison.Ordinal))
                {
                    codeViolations.Add(Path.GetRelativePath(root, csFile));
                }
            }
        }

        Assert.Empty(csprojViolations);
        Assert.Empty(codeViolations);
    }

    [Fact]
    public void Src_PrivacyRedline_NoSensitiveIdentifiersPassedToLoggingSinks()
    {
        var root = FindRepositoryRoot();
        var srcDir = Path.Combine(root, "src");
        var csFiles = EnumerateProjectFiles(srcDir, ".cs");

        var loggingSinkPattern = new Regex(
            @"\b(Debug|Trace|Console)\.(Write|WriteLine|TraceInformation|TraceWarning|TraceError)\s*\(([^;]*)\);",
            RegexOptions.Singleline);

        var violations = new List<string>();
        foreach (var file in csFiles)
        {
            var content = File.ReadAllText(file);
            foreach (Match match in loggingSinkPattern.Matches(content))
            {
                var callArgs = match.Groups[3].Value;
                foreach (var sensitive in SensitiveIdentifiers)
                {
                    if (callArgs.Contains(sensitive, StringComparison.OrdinalIgnoreCase))
                    {
                        violations.Add($"{Path.GetRelativePath(root, file)}: {match.Value}");
                    }
                }
            }
        }

        Assert.Empty(violations);
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "QuickTranslate.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate QuickTranslate.sln walking up from '{AppContext.BaseDirectory}'.");
    }

    private static IReadOnlyList<string> EnumerateProjectFiles(string rootDirectory, params string[] extensions)
    {
        if (!Directory.Exists(rootDirectory))
        {
            return [];
        }

        var extSet = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);
        var results = new List<string>();
        var stack = new Stack<string>();
        stack.Push(rootDirectory);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            foreach (var subDir in Directory.EnumerateDirectories(current))
            {
                var name = Path.GetFileName(subDir);
                if (IgnoredDirectories.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                stack.Push(subDir);
            }

            foreach (var file in Directory.EnumerateFiles(current))
            {
                if (string.Equals(Path.GetFileName(file), nameof(StaticComplianceAuditTests) + ".cs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (extSet.Contains(Path.GetExtension(file)))
                {
                    results.Add(file);
                }
            }
        }

        results.Sort(StringComparer.Ordinal);
        return results;
    }
}
