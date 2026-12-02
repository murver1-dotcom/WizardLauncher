// layer: test | responsibility: serialises tests that override the sing-box executable
namespace Wizard.Launcher.Tests;

// Тесты, трогающие статический SingBoxRunner.ExecutableOverride, обязаны идти
// по одному: иначе параллельный класс подменит бинарь посреди старта.
[CollectionDefinition("singbox-executable")]
public sealed class SingBoxExecutableCollection;
