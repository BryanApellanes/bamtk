using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bam.Desk
{
    /// <summary>
    /// One key's entry for a level's lanes file on the desk's server: the lane it signs for, its handle, the level, the
    /// ECC public key and that key's fingerprint. It holds nothing private. The desk's <c>LaneKeyFile</c>
    /// (bam.sites#236) recomputes the fingerprint from <see cref="PublicKey"/> and refuses an entry it doesn't match.
    /// </summary>
    /// <param name="Lane">The lane the key signs for, such as <c>client</c>.</param>
    /// <param name="Handle">The key's handle, unique per key: <c>&lt;lane&gt;.&lt;machine&gt;.&lt;level&gt;</c> by default.</param>
    /// <param name="Level">The level: <c>dev</c>, <c>test</c> or <c>production</c>.</param>
    /// <param name="PublicKey">The ECC public key, as PEM: the key bam.protocol's request proofs are signed with.</param>
    /// <param name="Fingerprint">The ECC key's fingerprint: SHA-256 of its canonical DER SubjectPublicKeyInfo, 64 lower-case hex digits.</param>
    public sealed record DeskKeyEntry(
        [property: JsonPropertyName("lane")] string Lane,
        [property: JsonPropertyName("handle")] string Handle,
        [property: JsonPropertyName("level")] string Level,
        [property: JsonPropertyName("publicKey")] string PublicKey,
        [property: JsonPropertyName("fingerprint")] string Fingerprint)
    {
        private static readonly JsonSerializerOptions Indented = new JsonSerializerOptions
        {
            WriteIndented = true,
            // The entry goes into a JSON file, never into HTML, so a PEM's '+' is written as itself, not as an escape.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>The entry as one JSON object, fields in the order above, ready to paste into a lanes file's <c>keys</c>.</summary>
        /// <returns>The JSON.</returns>
        public string ToJson()
        {
            return JsonSerializer.Serialize(this, Indented);
        }

        /// <summary>Reads an entry written by <see cref="ToJson"/>.</summary>
        /// <param name="json">The JSON.</param>
        /// <returns>The entry, or null when the JSON is <c>null</c>.</returns>
        public static DeskKeyEntry? FromJson(string json)
        {
            return JsonSerializer.Deserialize<DeskKeyEntry>(json);
        }
    }
}
