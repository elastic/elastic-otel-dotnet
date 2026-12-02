// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Configuration;

/// <summary>
/// Publishes an immutable settings instance to hot-path readers.
/// </summary>
/// <remarks>
/// <see cref="Current"/> is a lock-free volatile read; callers should read it once per callback and use that
/// instance throughout. <see cref="TryPublish"/> and <see cref="Freeze"/> are serialized by a writer lock. Once frozen,
/// the holder rejects further publications and keeps returning its final instance, so a still-live consumer retains the
/// last published settings.
/// </remarks>
internal sealed class SettingsHolder<T> where T : class
{
	private readonly Lock _writeLock = new();
	private volatile T _current;
	private bool _frozen;

	internal SettingsHolder(T initial) => _current = initial;

	internal T Current => _current;

	internal bool IsFrozen
	{
		get
		{
			using (_writeLock.EnterScope())
				return _frozen;
		}
	}

	/// <summary>
	/// Replaces the published instance as a whole.
	/// </summary>
	/// <returns><c>true</c> if the instance was published; <c>false</c> if the holder is frozen.</returns>
	internal bool TryPublish(T next)
	{
		using (_writeLock.EnterScope())
		{
			if (_frozen)
				return false;

			_current = next;
			return true;
		}
	}

	/// <summary>
	/// Prevents any future publication. Idempotent; the current instance remains available.
	/// </summary>
	internal void Freeze()
	{
		using (_writeLock.EnterScope())
			_frozen = true;
	}
}
