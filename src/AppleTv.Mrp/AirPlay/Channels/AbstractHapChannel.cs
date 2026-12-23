// Copyright (c) 2026 Neil Colvin. Licensed under the MIT License.
// See LICENSE file in the repository root for full license text.

using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

using AppleTvControlLibrary.Mrp.AirPlay.Auth;

namespace AppleTvControlLibrary.Mrp.AirPlay.Channels;

/// <summary>
/// Base class for a TCP connection using HAP encryption and length-based segmenting, as used by
/// the AirPlay 2 event and data-stream channels.
/// </summary>
/// <remarks>
/// This is the transport-level piece; message-specific encode/decode and dispatch belong to
/// subclasses (see <see cref="DataStreamChannel"/>).
/// </remarks>
// pyatv/auth/hap_channel.py (AbstractHAPChannel) — line 16-71 as of pyatv 0.18.0
public abstract class AbstractHapChannel : IDisposable
	{
	private readonly HapSession _session = new ();

	// One writer owns both encryption and transmission. Protocol replies and app
	// sends share this queue, including while a preceding socket write is pending.
	private readonly System.Collections.Concurrent.ConcurrentQueue<(byte[] Data, TaskCompletionSource<bool> Done)> _writes = new ();
	private int _writing;
	private Exception? _writeError;
	private TcpClient? _client;
	private NetworkStream? _stream;
	private Thread? _readThread;
	private volatile bool _disposed;

	/// <summary>Initializes a new instance of the <see cref="AbstractHapChannel"/> class.</summary>
	/// <param name="outputKey">The key used to encrypt outgoing data.</param>
	/// <param name="inputKey">The key used to decrypt incoming data.</param>
	// pyatv/auth/hap_channel.py (__init__) — line 19-24 as of pyatv 0.18.0
	protected AbstractHapChannel (byte[] outputKey, byte[] inputKey) => _session.Enable (outputKey, inputKey);

	/// <summary>Gets the accumulated, decrypted-but-not-yet-consumed receive buffer.</summary>
	/// <remarks>Subclasses drain this in <see cref="HandleReceived"/> as complete messages become available.</remarks>
	/// <value>The accumulated, decrypted-but-not-yet-consumed receive buffer.</value>
	protected System.Collections.Generic.List<byte> Buffer
		{
		get;
		} = [];

	/// <summary>Connect to the remote endpoint and start the background read loop.</summary>
	/// <param name="address">The remote address.</param>
	/// <param name="port">The remote port.</param>
	/// <param name="cancellationToken">A token used to cancel the connection attempt.</param>
	/// <returns>A task that completes when the remote connection is established and the read loop has started.</returns>
	// pyatv/auth/hap_channel.py (setup_channel) — line 79-96 as of pyatv 0.18.0
	public async Task ConnectAsync (string address, int port, CancellationToken cancellationToken = default)
		{
		var client = new TcpClient ();
		using CancellationTokenRegistration registration = cancellationToken.Register (static state => ((TcpClient)state!).Close (), client);
		try
			{
			await client.ConnectAsync (address, port).ConfigureAwait (false);
			cancellationToken.ThrowIfCancellationRequested ();
			}
		catch
			{
			client.Dispose ();
			throw;
			}

		_client = client;
		_stream = client.GetStream ();
		_readThread = new Thread (ReadLoop)
			{
			IsBackground = true,
			Name = GetType ().Name + "-Read",
			};
		_readThread.Start ();
		}

	/// <summary>Send raw (pre-encryption) data to the remote device.</summary>
	/// <param name="data">The plaintext to encrypt and send.</param>
	// pyatv/auth/hap_channel.py (send) — line 65-70 as of pyatv 0.18.0
	protected internal void Send (byte[] data) => SendAsync (data).GetAwaiter ().GetResult ();

	internal Task SendAsync (byte[] data)
		{
		if (_stream is null)
			{
			throw new InvalidOperationException ("not connected");
			}

		var done = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
		_writes.Enqueue ((data, done));
		if (Interlocked.CompareExchange (ref _writing, 1, 0) == 0)
			{
			_ = WritePendingAsync ();
			}

		return done.Task;
		}

	private async Task WritePendingAsync ()
		{
		while (true)
			{
			while (_writes.TryDequeue (out var write))
				{
				if (_writeError != null)
					{
					_ = write.Done.TrySetException (_writeError);
					continue;
					}

				try
					{
#if NET8_0_OR_GREATER
					ObjectDisposedException.ThrowIf (_disposed, this);
#else
					if (_disposed)
						{
						throw new ObjectDisposedException (GetType ().Name);
						}
#endif

					byte[] encrypted = _session.Encrypt (write.Data);
#if NET8_0_OR_GREATER
					await _stream!.WriteAsync (encrypted.AsMemory ()).ConfigureAwait (false);
#else
					await _stream!.WriteAsync (encrypted, 0, encrypted.Length).ConfigureAwait (false);
#endif
					_ = write.Done.TrySetResult (true);
					}
				catch (Exception error)
					{
					// A partial write cannot be retried on this stream.
					_writeError = error;
					_ = write.Done.TrySetException (error);
					try
						{
						_client?.Close ();
						}
					catch (Exception)
						{
						// The terminal write error takes precedence.
						}
					}
				}

			_ = Interlocked.Exchange (ref _writing, 0);
			if (_writes.IsEmpty || Interlocked.CompareExchange (ref _writing, 1, 0) != 0)
				{
				return;
				}
			}
		}

	/// <summary>Handle data that has been decrypted and appended to <see cref="Buffer"/>.</summary>
	// pyatv/auth/hap_channel.py (handle_received) — abstract method, line 58-59 as of pyatv 0.18.0
	protected abstract void HandleReceived ();

	/// <summary>Called when the underlying connection is dropped, cleanly or otherwise.</summary>
	/// <param name="exception">The exception that caused the drop, or <see langword="null"/> for a clean close.</param>
	// pyatv/auth/hap_channel.py (connection_lost) — line 73-75 as of pyatv 0.18.0
	protected virtual void OnConnectionLost (Exception? exception)
		{
		}

	// pyatv/auth/hap_channel.py (data_received) — line 46-52 as of pyatv 0.18.0
	private void ReadLoop ()
		{
		if (_stream is null)
			{
			return;
			}

		byte[] readBuffer = new byte[4096];
		Exception? fault = null;
		try
			{
			while (!_disposed)
				{
				int read = _stream.Read (readBuffer, 0, readBuffer.Length);
				if (read == 0)
					{
					break;
					}

				byte[] received = new byte[read];
				Array.Copy (readBuffer, received, read);
				byte[] decrypted = _session.Decrypt (received);
				if (decrypted.Length > 0)
					{
					Buffer.AddRange (decrypted);
					HandleReceived ();
					}
				}
			}
		catch (Exception ex) when (!_disposed)
			{
			fault = ex;
			}
		catch
			{
			// Expected once Dispose() closes the socket while a read is in progress.
			}
		finally
			{
			OnConnectionLost (_disposed ? null : fault);
			}
		}

	/// <summary>Closes the channel.</summary>
	// pyatv/auth/hap_channel.py (close) — line 35-38 as of pyatv 0.18.0
	public void Dispose ()
		{
		if (_disposed)
			{
			return;
			}

		_disposed = true;
		_client?.Close ();

		if (_readThread is { IsAlive: true } && Environment.CurrentManagedThreadId != _readThread.ManagedThreadId)
			{
			_ = _readThread.Join (TimeSpan.FromSeconds (2));
			}

		GC.SuppressFinalize (this);
		}
	}
