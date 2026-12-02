// layer: backend | responsibility: shared JSON serializer options for the API
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Wizard.Launcher;

public static class JsonOpts
{
    public static readonly JsonSerializerOptions Api = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };
}
