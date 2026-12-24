using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Cubby.Data;

/// <summary>A row read from the database, by column name.</summary>
public sealed class Row(Dictionary<string, object?> values)
{
    public long Long(string column) => Convert.ToInt64(values[column], CultureInfo.InvariantCulture);

    public long? LongOrNull(string column) => values[column] is null ? null : Long(column);

    public bool Bool(string column) => Long(column) != 0;

    public string Text(string column) => (string)values[column]!;

    public string? TextOrNull(string column) => values[column] as string;
}

/// <summary>
/// The SQLite file: its tables, its queries and its transactions.
/// Queries are written as $"... WHERE id = {id}" and each hole becomes a parameter, so a value is never pasted
/// into the SQL. The methods take only interpolated strings, never a plain string.
/// One connection serves the whole server, one statement at a time, so a transaction is never interleaved
/// with another request's writes.
/// </summary>
public sealed class Database : IDisposable
{
    /// <summary>Raise this, and add the ALTER TABLE step in Upgrade, when a table changes.</summary>
    public const int Version = 1;

    private readonly SqliteConnection connection;
    private readonly object gate = new();
    private SqliteTransaction? transaction;

    /// <summary>True when this start made the tables, so the samples and the first admin are added.</summary>
    public bool Created { get; }

    public Database(string path)
    {
        if (path != ":memory:") Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        Execute("PRAGMA foreign_keys = ON");
        Execute("PRAGMA busy_timeout = 5000");
        if (path != ":memory:") Execute("PRAGMA journal_mode = WAL");

        var version = Convert.ToInt32(Scalar("PRAGMA user_version"), CultureInfo.InvariantCulture);
        var tables = Convert.ToInt64(Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table'"), CultureInfo.InvariantCulture);
        if (version == 0 && tables == 0)
        {
            Execute(Schema);
            Execute($"PRAGMA user_version = {Version}");
            Created = true;
        }
        else if (version != Version)
        {
            connection.Dispose();
            throw new InvalidOperationException(
                $"The database at {path} is version {version}, but this server needs version {Version}. " +
                "Use the server that made it, or start over with a new data folder.");
        }
    }

    /// <summary>Every row the query finds.</summary>
    public List<Row> All(FormattableString sql)
    {
        lock (gate)
        {
            using var command = Command(sql);
            using var reader = command.ExecuteReader();
            var rows = new List<Row>();
            while (reader.Read())
            {
                var values = new Dictionary<string, object?>(reader.FieldCount, StringComparer.Ordinal);
                for (var i = 0; i < reader.FieldCount; i++) values[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(new Row(values));
            }
            return rows;
        }
    }

    /// <summary>The first row the query finds, or null.</summary>
    public Row? One(FormattableString sql) => All(sql).FirstOrDefault();

    /// <summary>Runs a statement and returns how many rows it changed.</summary>
    public int Run(FormattableString sql)
    {
        lock (gate)
        {
            using var command = Command(sql);
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>Runs an INSERT and returns the new row's id.</summary>
    public long Insert(FormattableString sql)
    {
        lock (gate)
        {
            using var command = Command(sql);
            command.ExecuteNonQuery();
            using var last = connection.CreateCommand();
            last.Transaction = transaction;
            last.CommandText = "SELECT last_insert_rowid()";
            return (long)last.ExecuteScalar()!;
        }
    }

    /// <summary>
    /// All or nothing: when the work throws, everything it changed is put back. Other requests wait until it ends,
    /// so keep it short, and never wait for a payment provider inside it. A transaction inside a transaction joins it.
    /// </summary>
    public T Transaction<T>(Func<T> work)
    {
        lock (gate)
        {
            if (transaction is not null) return work();
            transaction = connection.BeginTransaction();
            try
            {
                var result = work();
                transaction.Commit();
                return result;
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
            finally
            {
                transaction.Dispose();
                transaction = null;
            }
        }
    }

    public void Transaction(Action work) => Transaction(() =>
    {
        work();
        return true;
    });

    public void Dispose()
    {
        lock (gate) connection.Dispose();
    }

    private SqliteCommand Command(FormattableString sql)
    {
        var arguments = sql.GetArguments();
        var names = new object[arguments.Length];
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        for (var i = 0; i < arguments.Length; i++)
        {
            names[i] = $"$p{i}";
            command.Parameters.AddWithValue($"$p{i}", ToSql(arguments[i]));
        }
        command.CommandText = string.Format(CultureInfo.InvariantCulture, sql.Format, names);
        return command;
    }

    private static object ToSql(object? value) => value switch
    {
        null => DBNull.Value,
        bool flag => flag ? 1L : 0L,
        Enum choice => Json.EnumName(choice),
        _ => value,
    };

    private void Execute(string sql)
    {
        lock (gate)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }

    private object? Scalar(string sql)
    {
        lock (gate)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }
    }

    /// <summary>The tables of diagram 03.</summary>
    private const string Schema = """
        CREATE TABLE products (
          id INTEGER PRIMARY KEY,
          slug TEXT NOT NULL UNIQUE,
          name TEXT NOT NULL,
          category TEXT NOT NULL,
          description TEXT NOT NULL,
          details TEXT NOT NULL,
          price_cents INTEGER NOT NULL,
          featured INTEGER NOT NULL,
          active INTEGER NOT NULL,
          model TEXT
        );
        CREATE TABLE variants (
          id INTEGER PRIMARY KEY,
          product_id INTEGER NOT NULL REFERENCES products(id),
          name TEXT NOT NULL,
          color TEXT NOT NULL,
          images TEXT NOT NULL,
          stock INTEGER NOT NULL CHECK (stock >= 0)
        );
        CREATE INDEX variants_by_product ON variants(product_id);
        CREATE TABLE users (
          id INTEGER PRIMARY KEY,
          email TEXT NOT NULL UNIQUE,
          name TEXT NOT NULL,
          role TEXT NOT NULL,
          password_hash TEXT NOT NULL,
          two_step_secret TEXT,
          two_step_used INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE sessions (
          token_hash TEXT PRIMARY KEY,
          user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
          expires_at INTEGER NOT NULL
        );
        CREATE INDEX sessions_by_user ON sessions(user_id);
        CREATE TABLE shop_settings (
          id INTEGER PRIMARY KEY CHECK (id = 1),
          value TEXT NOT NULL
        );
        CREATE TABLE coupons (
          code TEXT PRIMARY KEY,
          percent_off INTEGER NOT NULL,
          min_subtotal_cents INTEGER NOT NULL
        );
        CREATE TABLE orders (
          id INTEGER PRIMARY KEY,
          number TEXT NOT NULL UNIQUE,
          token TEXT NOT NULL UNIQUE,
          request_key TEXT NOT NULL UNIQUE,
          user_id INTEGER REFERENCES users(id) ON DELETE SET NULL,
          email TEXT NOT NULL,
          address TEXT NOT NULL,
          subtotal_cents INTEGER NOT NULL,
          discount_cents INTEGER NOT NULL,
          shipping_cents INTEGER NOT NULL,
          total_cents INTEGER NOT NULL,
          coupon_code TEXT,
          payment_method TEXT NOT NULL,
          payment_status TEXT NOT NULL,
          status TEXT NOT NULL,
          created_at TEXT NOT NULL
        );
        CREATE INDEX orders_by_user ON orders(user_id);
        CREATE INDEX orders_by_status ON orders(status);
        CREATE TABLE order_lines (
          id INTEGER PRIMARY KEY,
          order_id INTEGER NOT NULL REFERENCES orders(id),
          variant_id INTEGER NOT NULL,
          product_slug TEXT NOT NULL,
          name TEXT NOT NULL,
          variant_name TEXT NOT NULL,
          unit_cents INTEGER NOT NULL,
          qty INTEGER NOT NULL
        );
        CREATE INDEX order_lines_by_order ON order_lines(order_id);
        CREATE TABLE order_events (
          id INTEGER PRIMARY KEY,
          order_id INTEGER NOT NULL REFERENCES orders(id),
          status TEXT NOT NULL,
          at TEXT NOT NULL
        );
        CREATE INDEX order_events_by_order ON order_events(order_id);
        CREATE TABLE payments (
          id TEXT PRIMARY KEY,
          order_id INTEGER NOT NULL REFERENCES orders(id),
          method TEXT NOT NULL,
          reference TEXT,
          transaction_id TEXT,
          amount_cents INTEGER NOT NULL,
          status TEXT NOT NULL,
          created_at TEXT NOT NULL
        );
        CREATE INDEX payments_by_order ON payments(order_id);
        CREATE TABLE provider_tokens (
          name TEXT PRIMARY KEY,
          value TEXT NOT NULL,
          expires_at INTEGER NOT NULL
        );
        CREATE TABLE security_events (
          id INTEGER PRIMARY KEY,
          at TEXT NOT NULL,
          kind TEXT NOT NULL,
          email TEXT,
          ip TEXT,
          detail TEXT
        );
        """;
}
