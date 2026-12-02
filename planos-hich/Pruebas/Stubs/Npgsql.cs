// Imitación mínima de Npgsql para las pruebas automáticas (sin servidor PostgreSQL).
// Las pruebas usan LectorBase.Simular para inventar los carritos; si algo llega a
// la "base" de aquí, contesta como un servidor apagado.
namespace Npgsql
{
    public sealed class NpgsqlConnectionStringBuilder
    {
        public string Host { get; set; } public int Port { get; set; } public string Database { get; set; }
        public string Username { get; set; } public string Password { get; set; } public string ApplicationName { get; set; }
        public int Timeout { get; set; } public int CommandTimeout { get; set; } public int MaxPoolSize { get; set; }
        public string ConnectionString => $"Host={Host};Port={Port};Database={Database};Username={Username}";
    }
    public sealed class NpgsqlDataSource : IDisposable
    {
        public static NpgsqlDataSource Create(string cadena) => new();
        public NpgsqlCommand CreateCommand(string sql = null) => new();
        public void Dispose() { }
    }
    public sealed class NpgsqlCommand : IAsyncDisposable
    {
        public Task<NpgsqlDataReader> ExecuteReaderAsync(CancellationToken ct = default) =>
            throw new System.Net.Sockets.SocketException(10061);   // "conexión rechazada"
        public ValueTask DisposeAsync() => default;
    }
    public sealed class NpgsqlDataReader : IAsyncDisposable
    {
        public Task<bool> ReadAsync(CancellationToken ct = default) => Task.FromResult(false);
        public bool IsDBNull(int i) => true;
        public object GetValue(int i) => null;
        public ValueTask DisposeAsync() => default;
    }
    public sealed class PostgresException : Exception
    {
        public PostgresException(string sqlState, string mensaje) : base(mensaje) { SqlState = sqlState; MessageText = mensaje; }
        public string SqlState { get; } public string MessageText { get; }
    }
}
