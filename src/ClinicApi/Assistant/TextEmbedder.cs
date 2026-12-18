using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ClinicApi.Domain;
using Pgvector;

namespace ClinicApi.Assistant;

/// <summary>Deterministic local bag-of-words embedding so the RAG path runs offline with a fixed vector size.</summary>
public static class TextEmbedder
{
    public static Vector Embed(string text)
    {
        var vector = new float[ClinicDocument.EmbeddingDimensions];
        foreach (Match match in Regex.Matches(text.ToLowerInvariant(), @"[a-z0-9]+"))
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(match.Value));
            var index = (int)(BinaryPrimitives.ReadUInt32BigEndian(hash) % (uint)vector.Length);
            vector[index] += (hash[4] & 1) == 0 ? 1f : -1f;
        }

        var norm = MathF.Sqrt(vector.Sum(value => value * value));
        if (norm > 0)
        {
            for (var i = 0; i < vector.Length; i++)
                vector[i] /= norm;
        }
        return new Vector(vector);
    }
}
