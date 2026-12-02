// layer: test | responsibility: paths and bytes of synthetic fixture assemblies
namespace Wizard.Launcher.Tests;

internal static class Fixture
{
    public static string Dir => AppContext.BaseDirectory;

    public static string Path(string fileName) => System.IO.Path.Combine(Dir, fileName);

    public static byte[] Bytes(string fileName) => File.ReadAllBytes(Path(fileName));
}
