using Pgvector;

namespace ClinicApi.Domain;

public sealed record ClinicDocument(Guid Id, string Title, string Content, Vector Embedding)
{
    public const int EmbeddingDimensions = 256;
}
