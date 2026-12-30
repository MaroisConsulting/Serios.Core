using System.Data;
using System.Data.Common;
using System.Globalization;

namespace Serios.Core
{
    /// <summary>
    /// The rows of a result set, read into memory, behind the <see cref="IDataReader"/> interface the
    /// materialisers already use. The async query methods read a result set with ReadAsync into one of
    /// these, close the connection's reader, and then let the same synchronous code that turns rows into
    /// entities and projections run on it, so there is a single copy of that code. Only the members the
    /// materialisers need are implemented; the rest throw <see cref="NotSupportedException"/>.
    /// Column names are kept exactly as the database returned them, including repeated names, which a
    /// DataTable would rename.
    /// </summary>
    internal sealed class BufferedDataReader : IDataReader
    {
        private readonly string[] _names;
        private readonly string[] _typeNames;
        private readonly Type[] _types;
        private readonly List<object?[]> _rows;
        private int _position = -1;
        private bool _closed;

        private BufferedDataReader(string[] names, string[] typeNames, Type[] types, List<object?[]> rows)
        {
            _names = names;
            _typeNames = typeNames;
            _types = types;
            _rows = rows;
        }

        /// <summary>Reads every row of the reader's current result set, without blocking the thread.</summary>
        /// <param name="source">The reader, before its first row.</param>
        /// <param name="cancellationToken">Cancels the read.</param>
        internal static async Task<BufferedDataReader> LoadAsync(DbDataReader source, CancellationToken cancellationToken)
        {
            var (names, typeNames, types) = Describe(source);
            var rows = new List<object?[]>();

            while (await source.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var row = new object?[names.Length];
                source.GetValues(row!);
                rows.Add(row);
            }

            return new BufferedDataReader(names, typeNames, types, rows);
        }

        /// <summary>Reads every row of the reader's current result set, for a provider whose commands have no async methods.</summary>
        /// <param name="source">The reader, before its first row.</param>
        internal static BufferedDataReader Load(IDataReader source)
        {
            var (names, typeNames, types) = Describe(source);
            var rows = new List<object?[]>();

            while (source.Read())
            {
                var row = new object?[names.Length];
                source.GetValues(row!);
                rows.Add(row);
            }

            return new BufferedDataReader(names, typeNames, types, rows);
        }

        private static (string[] Names, string[] TypeNames, Type[] Types) Describe(IDataRecord source)
        {
            int count = source.FieldCount;
            var names = new string[count];
            var typeNames = new string[count];
            var types = new Type[count];

            for (int i = 0; i < count; i++)
            {
                names[i] = source.GetName(i);
                typeNames[i] = source.GetDataTypeName(i);
                types[i] = source.GetFieldType(i);
            }

            return (names, typeNames, types);
        }

        /// <inheritdoc/>
        public int FieldCount => _names.Length;

        /// <inheritdoc/>
        public bool Read()
        {
            if (_position + 1 >= _rows.Count)
            {
                _position = _rows.Count;
                return false;
            }

            _position++;
            return true;
        }

        private object?[] Current =>
            _position >= 0 && _position < _rows.Count
                ? _rows[_position]
                : throw new InvalidOperationException("The reader is not positioned on a row.");

        /// <inheritdoc/>
        public string GetName(int i) => _names[i];

        /// <inheritdoc/>
        public string GetDataTypeName(int i) => _typeNames[i];

        /// <inheritdoc/>
        public Type GetFieldType(int i) => _types[i];

        /// <inheritdoc/>
        public int GetOrdinal(string name)
        {
            for (int i = 0; i < _names.Length; i++)
                if (string.Equals(_names[i], name, StringComparison.Ordinal))
                    return i;

            for (int i = 0; i < _names.Length; i++)
                if (string.Equals(_names[i], name, StringComparison.OrdinalIgnoreCase))
                    return i;

            throw new IndexOutOfRangeException(name);
        }

        /// <inheritdoc/>
        public object GetValue(int i) => Current[i] ?? DBNull.Value;

        /// <inheritdoc/>
        public int GetValues(object[] values)
        {
            var row = Current;
            int count = Math.Min(values.Length, row.Length);
            for (int i = 0; i < count; i++)
                values[i] = row[i] ?? DBNull.Value;

            return count;
        }

        /// <inheritdoc/>
        public bool IsDBNull(int i) => Current[i] is null or DBNull;

        /// <inheritdoc/>
        public object this[int i] => GetValue(i);

        /// <inheritdoc/>
        public object this[string name] => GetValue(GetOrdinal(name));

        /// <inheritdoc/>
        public bool GetBoolean(int i) => Convert.ToBoolean(GetValue(i), CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        public byte GetByte(int i) => Convert.ToByte(GetValue(i), CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        public char GetChar(int i) => Convert.ToChar(GetValue(i), CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        public DateTime GetDateTime(int i) => Convert.ToDateTime(GetValue(i), CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        public decimal GetDecimal(int i) => Convert.ToDecimal(GetValue(i), CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        public double GetDouble(int i) => Convert.ToDouble(GetValue(i), CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        public float GetFloat(int i) => Convert.ToSingle(GetValue(i), CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        public Guid GetGuid(int i) => GetValue(i) is Guid guid ? guid : Guid.Parse(Convert.ToString(GetValue(i), CultureInfo.InvariantCulture)!);

        /// <inheritdoc/>
        public short GetInt16(int i) => Convert.ToInt16(GetValue(i), CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        public int GetInt32(int i) => Convert.ToInt32(GetValue(i), CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        public long GetInt64(int i) => Convert.ToInt64(GetValue(i), CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        public string GetString(int i) => Convert.ToString(GetValue(i), CultureInfo.InvariantCulture)!;

        /// <inheritdoc/>
        public long GetBytes(int i, long fieldOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

        /// <inheritdoc/>
        public long GetChars(int i, long fieldOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

        /// <inheritdoc/>
        public IDataReader GetData(int i) => throw new NotSupportedException();

        /// <inheritdoc/>
        public DataTable GetSchemaTable() => throw new NotSupportedException();

        /// <inheritdoc/>
        public bool NextResult() => false;

        /// <inheritdoc/>
        public int Depth => 0;

        /// <inheritdoc/>
        public bool IsClosed => _closed;

        /// <inheritdoc/>
        public int RecordsAffected => -1;

        /// <inheritdoc/>
        public void Close() => _closed = true;

        /// <inheritdoc/>
        public void Dispose() => Close();
    }
}
