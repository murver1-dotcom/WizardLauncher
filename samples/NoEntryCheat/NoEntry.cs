// layer: game | responsibility: sample foreign DLL with no ModuleInitializer and no Bootstrap
namespace NoEntryCheat;

/// <summary>
/// Чужой .NET DLL без точки входа: загрузчик не должен считать его «loaded».
/// </summary>
public static class Marker
{
    public static int Value => 42;
}
