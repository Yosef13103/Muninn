using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace QuickClip.Updates;

// Compare all pre-upgrade columns of every legacy table, not just counts.
// Schema upgrades may add tables and columns; they may not rewrite existing
// identities, paths, annotations, collection memberships, or other values.
// Runs only on the isolated migration candidate, never the legacy database.
internal static class LibraryContentProof
{
    internal sealed record Table(string[] Columns, long Rows, string Sha256);

    internal static Dictionary<string, Table> Read(SqliteConnection connection, CancellationToken token)
    {
        var names = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_schema WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
            using var reader = command.ExecuteReader();
            while (reader.Read()) names.Add(reader.GetString(0));
        }
        var result = new Dictionary<string, Table>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            token.ThrowIfCancellationRequested();
            string[] columns = Columns(connection, name);
            if (columns.Length == 0) throw new PersonalProfileMigrationException("Legacy library table has no readable columns.");
            result.Add(name, ReadTable(connection, name, columns, token));
        }
        return result;
    }

    internal static void Verify(SqliteConnection connection, IReadOnlyDictionary<string, Table> original, CancellationToken token)
    {
        foreach (var (name, expected) in original)
        {
            token.ThrowIfCancellationRequested();
            var columns = Columns(connection, name).ToHashSet(StringComparer.Ordinal);
            if (expected.Columns.Any(column => !columns.Contains(column)))
                throw new PersonalProfileMigrationException("Activation removed a legacy library column.");
            var actual = ReadTable(connection, name, expected.Columns, token);
            if (actual.Rows != expected.Rows || actual.Sha256 != expected.Sha256)
                throw new PersonalProfileMigrationException("Activation changed legacy library contents or identities.");
        }
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    private static string[] Columns(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM pragma_table_info($table) ORDER BY cid;";
        command.Parameters.AddWithValue("$table", table);
        using var reader = command.ExecuteReader();
        var columns = new List<string>();
        while (reader.Read()) columns.Add(reader.GetString(0));
        return columns.ToArray();
    }

    private static Table ReadTable(SqliteConnection connection, string table, string[] columns, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var command = connection.CreateCommand();
        string[] quoted = columns.Select(Quote).ToArray();
        // Type ordering disambiguates SQLite's numeric-equivalent values.
        // Explicit binary collation prevents case-insensitive ties.
        string order = string.Join(",", quoted.Select(c => $"typeof({c}),{c} COLLATE BINARY"));
        command.CommandText = $"SELECT {string.Join(",", quoted)} FROM {Quote(table)} ORDER BY {order};";
        using var reader = command.ExecuteReader();
        long rows = 0;
        foreach (string column in columns) AddText(hash, column);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            rows++;
            for (int i = 0; i < columns.Length; i++)
            {
                switch (reader.GetValue(i))
                {
                    case DBNull:
                        hash.AppendData(new byte[] { 0 });
                        break;
                    case long integer:
                        hash.AppendData(new byte[] { 1 });
                        AddLong(hash, integer);
                        break;
                    case double real:
                        hash.AppendData(new byte[] { 2 });
                        AddLong(hash, BitConverter.DoubleToInt64Bits(real == 0 ? 0 : real));
                        break;
                    case string text:
                        hash.AppendData(new byte[] { 3 });
                        AddText(hash, text);
                        break;
                    case byte[] blob:
                        hash.AppendData(new byte[] { 4 });
                        AddLong(hash, blob.LongLength);
                        hash.AppendData(blob);
                        break;
                    default:
                        throw new PersonalProfileMigrationException("Unsupported legacy library value type.");
                }
            }
        }
        return new(columns, rows, Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static void AddText(IncrementalHash hash, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        AddLong(hash, bytes.LongLength);
        hash.AppendData(bytes);
    }

    private static void AddLong(IncrementalHash hash, long value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        hash.AppendData(bytes);
    }
}
