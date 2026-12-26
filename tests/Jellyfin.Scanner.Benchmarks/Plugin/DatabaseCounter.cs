using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Jellyfin.Scanner.Benchmarks.Plugin;

/// <summary>
/// Counts what Entity Framework does, without any change to the server.
/// </summary>
internal sealed class DatabaseCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private static readonly string[] _kinds = ["SELECT", "INSERT", "UPDATE", "DELETE", "other"];

    private readonly long[] _commands = new long[_kinds.Length];
    private readonly List<IDisposable> _subscriptions = [];
    private readonly ConcurrentDictionary<DbTransaction, long> _transactionCommands = new();
    private long _commandTicks;
    private long _rowsRead;
    private long _transactions;
    private long _maxTransactionCommands;
    private long _maxTransactionTicks;
    private long _saves;
    private long _failures;

    /// <summary>
    /// Gets the counters.
    /// </summary>
    /// <returns>The counters by name.</returns>
    public Dictionary<string, double> Read()
    {
        var values = _kinds.Select((k, i) => (k, i)).ToDictionary(k => "db" + k.k, k => (double)Interlocked.Read(ref _commands[k.i]));
        values["dbCommands"] = values.Values.Sum();
        values["dbCommandSeconds"] = TimeSpan.FromTicks(Interlocked.Read(ref _commandTicks)).TotalSeconds;
        values["dbRowsRead"] = Interlocked.Read(ref _rowsRead);
        values["dbTransactions"] = Interlocked.Read(ref _transactions);
        values["dbMaxTransactionCommands"] = Interlocked.Read(ref _maxTransactionCommands);
        values["dbMaxTransactionSeconds"] = TimeSpan.FromTicks(Interlocked.Read(ref _maxTransactionTicks)).TotalSeconds;
        values["dbSaveChanges"] = Interlocked.Read(ref _saves);
        values["dbFailures"] = Interlocked.Read(ref _failures);
        return values;
    }

    /// <summary>
    /// Starts counting.
    /// </summary>
    public void Start() => _subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));

    /// <inheritdoc />
    public void OnNext(DiagnosticListener value)
    {
        if (value.Name == "Microsoft.EntityFrameworkCore")
        {
            _subscriptions.Add(value.Subscribe(this, name => IsCounted(name)));
        }
    }

    /// <inheritdoc />
    public void OnNext(KeyValuePair<string, object?> value)
    {
        switch (value.Value)
        {
            case CommandExecutedEventData e:
                Interlocked.Increment(ref _commands[GetKind(e.Command)]);
                Interlocked.Add(ref _commandTicks, e.Duration.Ticks);
                if (e.Command.Transaction is { } transaction)
                {
                    _transactionCommands.AddOrUpdate(transaction, 1, (_, count) => count + 1);
                }

                break;
            case DataReaderDisposingEventData e:
                Interlocked.Add(ref _rowsRead, e.ReadCount);
                break;
            case CommandErrorEventData:
                Interlocked.Increment(ref _failures);
                break;
            case SaveChangesCompletedEventData:
                Interlocked.Increment(ref _saves);
                break;
            // How long the database writer is held, and for how much.
            case TransactionEndEventData e:
                _transactionCommands.TryRemove(e.Transaction, out var commands);
                if (value.Key == RelationalEventId.TransactionCommitted.Name)
                {
                    Interlocked.Increment(ref _transactions);
                    SetMax(ref _maxTransactionCommands, commands);
                    SetMax(ref _maxTransactionTicks, e.Duration.Ticks);
                }

                break;
        }
    }

    /// <inheritdoc />
    public void OnCompleted()
    {
    }

    /// <inheritdoc />
    public void OnError(Exception error)
    {
    }

    /// <inheritdoc />
    public void Dispose() => _subscriptions.ForEach(s => s.Dispose());

    private static bool IsCounted(string name)
        => name == RelationalEventId.CommandExecuted.Name
            || name == RelationalEventId.CommandError.Name
            || name == RelationalEventId.DataReaderDisposing.Name
            || name == RelationalEventId.TransactionCommitted.Name
            || name == RelationalEventId.TransactionRolledBack.Name
            || name == CoreEventId.SaveChangesCompleted.Name;

    private static void SetMax(ref long target, long value)
    {
        var current = Interlocked.Read(ref target);
        while (value > current)
        {
            var found = Interlocked.CompareExchange(ref target, value, current);
            if (found == current)
            {
                return;
            }

            current = found;
        }
    }

    private static int GetKind(DbCommand command)
    {
        // Tags of a query are comments in front of it.
        var text = command.CommandText.AsSpan().TrimStart();
        while (text.StartsWith("--", StringComparison.Ordinal))
        {
            var end = text.IndexOf('\n');
            text = end < 0 ? [] : text[(end + 1)..].TrimStart();
        }

        for (var i = 0; i < _kinds.Length - 1; i++)
        {
            if (text.StartsWith(_kinds[i], StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return text.StartsWith("WITH", StringComparison.OrdinalIgnoreCase) ? 0 : _kinds.Length - 1;
    }
}
