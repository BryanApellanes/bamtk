using Bam.Encryption;
using Bam.Protocol.Client.Enrollment;

namespace Bam.Desk
{
    /// <summary>
    /// A lane's desk key, opened to sign requests: the lane its entry names, its handle, its level and the key pair.
    /// The desk takes the lane from the key, never from a request, so <see cref="Lane"/> is only what this machine
    /// believes; the desk's lanes file decides.
    /// </summary>
    public sealed class DeskSigner : IDisposable
    {
        private readonly ActorKeys? _keys;
        private readonly IPrivateKeyProvider _privateKey;

        /// <summary>Wraps a key pair opened from the key folder.</summary>
        /// <param name="lane">The lane the key's entry names.</param>
        /// <param name="handle">The key's handle.</param>
        /// <param name="level">The level.</param>
        /// <param name="keys">The key pair; disposed with this.</param>
        public DeskSigner(string lane, string handle, string level, ActorKeys keys)
            : this(lane, handle, level, (keys ?? throw new ArgumentNullException(nameof(keys))).EccPrivateKey())
        {
            _keys = keys;
        }

        /// <summary>Wraps an ECC private key, as tests do.</summary>
        /// <param name="lane">The lane.</param>
        /// <param name="handle">The handle.</param>
        /// <param name="level">The level.</param>
        /// <param name="privateKey">The ECC private key the desk's lanes file has the public half of.</param>
        public DeskSigner(string lane, string handle, string level, IPrivateKeyProvider privateKey)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(lane);
            ArgumentException.ThrowIfNullOrWhiteSpace(handle);
            Lane = lane;
            Handle = handle;
            Level = DeskLevel.Parse(level);
            _privateKey = privateKey ?? throw new ArgumentNullException(nameof(privateKey));
        }

        /// <summary>The lane the key's entry names.</summary>
        public string Lane { get; }

        /// <summary>The key's handle.</summary>
        public string Handle { get; }

        /// <summary>The level the key is for.</summary>
        public string Level { get; }

        /// <summary>Whether this is the assistant's key, which reads the Inbox and posts for other lanes.</summary>
        public bool IsAssistant => string.Equals(Lane, DeskLanes.Assistant, StringComparison.Ordinal);

        /// <summary>The ECC private key, for <c>ActorAuthRequestDecorator</c>.</summary>
        public IPrivateKeyProvider PrivateKey => _privateKey;

        /// <inheritdoc />
        public void Dispose()
        {
            _keys?.Dispose();
        }
    }

    /// <summary>Lane names the client treats specially.</summary>
    public static class DeskLanes
    {
        /// <summary>The assistant's lane: the one whose key reads the Inbox, replies and posts for other lanes.</summary>
        public const string Assistant = "assistant";
    }
}
