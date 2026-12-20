using System;
using System.Diagnostics.CodeAnalysis;

namespace MonshouNoMusic.Core.Results;

/// <summary>
/// Resultado sin valor. <c>readonly struct</c>: devolverlo no asigna. El detalle textual es
/// opcional y solo se rellena en rutas de error (fuera de hot-paths).
/// </summary>
public readonly struct Result : IEquatable<Result>
{
    private Result(ErrorCode error, string? detail)
    {
        Error = error;
        Detail = detail;
    }

    public static Result Ok => default;

    public ErrorCode Error { get; }

    public string? Detail { get; }

    public bool IsSuccess => Error == ErrorCode.None;

    public bool IsFailure => Error != ErrorCode.None;

    public static Result Fail(ErrorCode error, string? detail = null)
    {
        if (error == ErrorCode.None)
        {
            throw new ArgumentException("Un fallo requiere un código distinto de None.", nameof(error));
        }

        return new Result(error, detail);
    }

    public bool Equals(Result other) => Error == other.Error && string.Equals(Detail, other.Detail, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is Result r && Equals(r);

    public override int GetHashCode() => HashCode.Combine(Error, Detail);

    public override string ToString() => IsSuccess ? "Ok" : $"{Error}: {Detail}";

    public static bool operator ==(Result left, Result right) => left.Equals(right);

    public static bool operator !=(Result left, Result right) => !left.Equals(right);
}

/// <summary>Resultado con valor.</summary>
public readonly struct Result<T>
{
    private readonly T? _value;

    private Result(T? value, ErrorCode error, string? detail)
    {
        _value = value;
        Error = error;
        Detail = detail;
    }

    public ErrorCode Error { get; }

    public string? Detail { get; }

    [MemberNotNullWhen(true, nameof(Value))]
    public bool IsSuccess => Error == ErrorCode.None;

    public bool IsFailure => Error != ErrorCode.None;

    /// <summary>Valor (solo válido si <see cref="IsSuccess"/>).</summary>
    public T? Value => _value;

    public static Result<T> Ok(T value) => new(value, ErrorCode.None, null);

    public static Result<T> Fail(ErrorCode error, string? detail = null)
    {
        if (error == ErrorCode.None)
        {
            throw new ArgumentException("Un fallo requiere un código distinto de None.", nameof(error));
        }

        return new Result<T>(default, error, detail);
    }

    public static implicit operator Result<T>(T value) => Ok(value);

    public bool TryGetValue([MaybeNullWhen(false)] out T value)
    {
        value = _value!;
        return IsSuccess;
    }

    public T GetValueOrDefault(T fallback) => IsSuccess ? _value! : fallback;

    /// <summary>Convierte a <see cref="Result"/> descartando el valor.</summary>
    public Result AsResult() => IsSuccess ? Result.Ok : Result.Fail(Error, Detail);

    public override string ToString() => IsSuccess ? $"Ok({_value})" : $"{Error}: {Detail}";
}
