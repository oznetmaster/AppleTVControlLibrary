// Copyright (c) 2026 Neil Colvin. Licensed under the MIT License.
// See LICENSE file in the repository root for full license text.

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;

using AppleTvControlLibrary.Mrp.AirPlay.Auth;
using AppleTvControlLibrary.Mrp.AirPlay.Channels;

using NUnit.Framework;

namespace AppleTv.Mrp.Tests.AirPlay;

[TestFixture]
[FixtureLifeCycle (LifeCycle.InstancePerTestCase)]
public sealed class HapChannelWriteTests
	{
	[Test]
	public async Task QueuedWritesKeepEncryptionAndWireOrderAsync ()
		{
		byte[] outputKey = new byte[32];
		byte[] inputKey = new byte[32];
		inputKey[0] = 1;
		var listener = new TcpListener (IPAddress.Loopback, 0);
		listener.Start ();
		try
			{
			using var channel = new DataStreamChannel (outputKey, inputKey);
			await channel.ConnectAsync ("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
			using TcpClient peer = await listener.AcceptTcpClientAsync ();
			var receiver = new HapSession ();
			receiver.Enable (inputKey, outputKey);
			MethodInfo sendAsync = typeof (AbstractHapChannel).GetMethod ("SendAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
			var expected = new List<byte> ();
			var writes = new List<Task> ();
			for (int index = 0; index < 16; index++)
				{
				var payload = new byte[64 * 1024];
				for (int offset = 0; offset < payload.Length; offset++)
					{
					payload[offset] = (byte)(index + offset);
					}
				expected.AddRange (payload);
				writes.Add ((Task)sendAsync.Invoke (channel, [payload])!);
				}

			var actual = new List<byte> ();
			var chunk = new byte[8192];
			Task deadline = Task.Delay (TimeSpan.FromSeconds (15));
			while (actual.Count < expected.Count)
				{
				Task<int> read = peer.GetStream ().ReadAsync (chunk, 0, chunk.Length);
				if (await Task.WhenAny (read, deadline) != read)
					{
					throw new TimeoutException ("The queued HAP writes did not reach the loopback peer.");
					}
				int count = await read;
				Assert.That (count, Is.GreaterThan (0));
				var received = new byte[count];
				Array.Copy (chunk, received, count);
				actual.AddRange (receiver.Decrypt (received));
				}
			Task completion = Task.WhenAll (writes);
			Assert.That (await Task.WhenAny (completion, deadline), Is.SameAs (completion));
			await completion;
			Assert.That (actual, Is.EqualTo (expected));
			}
		finally
			{
			listener.Stop ();
			}
		}
	}
