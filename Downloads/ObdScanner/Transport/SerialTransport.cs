using System.IO.Ports;

namespace ObdScanner.Transport;

/// <summary>
/// Bluetooth Classic (paired => virtual port) and USB K-line/ELM cables.
/// Windows: "COM5". macOS: "/dev/cu.OBDII" or "/dev/cu.usbserial-XXXX".
/// </summary>
public sealed class SerialTransport(string portName, int baud = 38400) : StreamTransport
{
    private SerialPort? _port;

    public static string[] ListPorts() => SerialPort.GetPortNames();

    public override Task OpenAsync(CancellationToken ct = default)
    {
        _port = new SerialPort(portName, baud, Parity.None, 8, StopBits.One)
        { ReadTimeout = 4000, WriteTimeout = 4000 };
        _port.Open();
        Stream = _port.BaseStream;
        return Task.CompletedTask;
    }

    public override ValueTask DisposeAsync()
    {
        _port?.Dispose();
        return base.DisposeAsync();
    }
}
