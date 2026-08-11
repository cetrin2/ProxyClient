namespace ProxyClient.Core;

public static class ProxyTunnelForwarder
{
    public static async Task RelayAsync(Stream source, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        var buffer = new byte[8192];

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                if (read == 0)
                {
                    break;
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                await destination.FlushAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // expected when the tunnel is stopped intentionally.
        }
        catch (ObjectDisposedException)
        {
            // expected when one side closes the stream during teardown.
        }
        catch (IOException)
        {
            // treat connection close as normal tunnel shutdown.
        }
    }
}
