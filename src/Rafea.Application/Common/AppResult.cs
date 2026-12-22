namespace Rafea.Application.Common;

public sealed record AppError(
    string Code,
    string TitleAr,
    int StatusCode = 400,
    string? DetailAr = null);

public sealed class AppResult<T>
{
    public bool IsSuccess { get; }
    public T? Value { get; }
    public AppError? Error { get; }

    private AppResult(T value)
    {
        IsSuccess = true;
        Value = value;
    }

    private AppResult(AppError error)
    {
        IsSuccess = false;
        Error = error;
    }

    public static AppResult<T> Ok(T value) => new(value);
    public static AppResult<T> Fail(string code, string titleAr, int statusCode = 400, string? detailAr = null)
        => new(new AppError(code, titleAr, statusCode, detailAr));
}

public interface ITenantContext
{
    Guid TenantId { get; }
    Guid BranchId { get; }
    Guid DeviceId { get; }
    string UserId { get; }
}
