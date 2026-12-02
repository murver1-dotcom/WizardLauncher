// layer: backend | responsibility: ApiException carrying the HTTP status and the error code
namespace Wizard.Launcher;

public sealed class ApiException : Exception
{
    public ApiException(int status, string code, string message) : base(message)
    {
        Status = status;
        Code = code;
    }

    public int Status { get; }
    public string Code { get; }
}
