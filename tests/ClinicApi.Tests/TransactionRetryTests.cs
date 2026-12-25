using ClinicApi.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ClinicApi.Tests;

public class TransactionRetryTests
{
    [Fact]
    public async Task RunAsync_RetriesSerializationFailure()
    {
        var attempts = 0;
        var resets = 0;

        var result = await TransactionRetry.RunAsync(
            () =>
            {
                attempts++;
                if (attempts < TransactionRetry.DefaultMaxAttempts)
                    throw new PostgresException("could not serialize access", "ERROR", "ERROR", "40001");
                return Task.FromResult(42);
            },
            () => resets++);

        Assert.Equal(42, result);
        Assert.Equal(3, attempts);
        Assert.Equal(2, resets);
    }

    [Fact]
    public async Task RunAsync_DoesNotRetryOtherFailures()
    {
        var attempts = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TransactionRetry.RunAsync<int>(
                async () =>
                {
                    attempts++;
                    await Task.Yield();
                    throw new InvalidOperationException("bad request");
                },
                () => attempts += 100));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task RunAsync_StopsAfterMaxAttempts()
    {
        var attempts = 0;
        var resets = 0;

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            TransactionRetry.RunAsync<int>(
                () =>
                {
                    attempts++;
                    throw new PostgresException("could not serialize access", "ERROR", "ERROR", "40001");
                },
                () => resets++));

        Assert.Equal(TransactionRetry.DefaultMaxAttempts, attempts);
        Assert.Equal(TransactionRetry.DefaultMaxAttempts - 1, resets);
        Assert.Equal("40001", exception.SqlState);
    }

    [Fact]
    public async Task RunAsync_HonorsCancellationDuringBackoff()
    {
        var attempts = 0;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TransactionRetry.RunAsync<int>(
                () =>
                {
                    attempts++;
                    throw new PostgresException("deadlock detected", "ERROR", "ERROR", "40P01");
                },
                () => { },
                cancellation.Token));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public void IsRetryable_FindsWrappedDeadlock()
    {
        var exception = new DbUpdateException(
            "update failed",
            new PostgresException("deadlock detected", "ERROR", "ERROR", "40P01"));

        Assert.True(TransactionRetry.IsRetryable(exception));
    }
}
