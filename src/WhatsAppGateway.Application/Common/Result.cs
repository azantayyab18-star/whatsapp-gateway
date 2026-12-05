namespace WhatsAppGateway.Application.Common;

// Simple result type so services never throw for expected/business-rule failures;
// exceptions stay reserved for truly unexpected conditions and are caught by the
// global exception middleware.
public readonly struct Result<T>
{
    public bool IsSuccess { get; }
    public T? Value { get; }
    public AppError? Error { get; }

    private Result(bool isSuccess, T? value, AppError? error)
    {
        IsSuccess = isSuccess;
        Value = value;
        Error = error;
    }

    public static Result<T> Success(T value) => new(true, value, null);
    public static Result<T> Failure(AppError error) => new(false, default, error);

    public static implicit operator Result<T>(AppError error) => Failure(error);
}
