namespace libplctag
{
    public enum PlcType { ControlLogix, Plc5, Slc500, LogixPccc, Micro800, MicroLogix, Omron }
    public enum Protocol { ab_eip, modbus_tcp }
    public sealed class Tag : IDisposable
    {
        public static Func<Tag, Task> AlLeer;          // para pruebas
        public byte[] Datos = Array.Empty<byte>();
        public string Name{get;set;} public string Gateway{get;set;} public string Path{get;set;}
        public PlcType? PlcType{get;set;} public Protocol? Protocol{get;set;} public TimeSpan Timeout{get;set;}
        public bool IsInitialized{get; private set;}
        public void Initialize(){ IsInitialized = true; }
        public Task InitializeAsync(CancellationToken token = default){ IsInitialized = true; return Task.CompletedTask; }
        public void Read(){}
        public Task ReadAsync(CancellationToken token = default) => AlLeer?.Invoke(this) ?? Task.CompletedTask;
        public int GetSize() => Datos.Length;
        public sbyte GetInt8(int o) => (sbyte)Datos[o];
        public short GetInt16(int o) => BitConverter.ToInt16(Datos, o);
        public int GetInt32(int o) => BitConverter.ToInt32(Datos, o);
        public long GetInt64(int o) => BitConverter.ToInt64(Datos, o);
        public float GetFloat32(int o) => BitConverter.ToSingle(Datos, o);
        public double GetFloat64(int o) => BitConverter.ToDouble(Datos, o);
        public byte[] GetBuffer() => (byte[])Datos.Clone();
        public void Dispose(){}
    }
}
