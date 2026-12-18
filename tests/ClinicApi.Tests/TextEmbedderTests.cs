using ClinicApi.Assistant;

namespace ClinicApi.Tests;

public class TextEmbedderTests
{
    [Fact]
    public void Embed_SameText_IsDeterministic()
    {
        var first = TextEmbedder.Embed("What should I bring to my appointment?").ToArray();
        var second = TextEmbedder.Embed("What should I bring to my appointment?").ToArray();

        Assert.Equal(first, second);
    }

    [Fact]
    public void Embed_IsUnitLength()
    {
        var vector = TextEmbedder.Embed("photo ID and insurance card").ToArray();

        Assert.Equal(1f, MathF.Sqrt(vector.Sum(value => value * value)), 3);
    }

    [Fact]
    public void RelatedDocument_IsCloserThanUnrelated()
    {
        var query = TextEmbedder.Embed("what should I bring to my appointment").ToArray();
        var bring = TextEmbedder.Embed(
            "What to bring Bring a photo ID and your insurance card to every appointment. Arrive 10 minutes early.").ToArray();
        var cancellation = TextEmbedder.Embed(
            "Cancellation policy Cancel or reschedule at least 24 hours before your appointment to avoid a missed-appointment fee.").ToArray();

        Assert.True(Dot(query, bring) > Dot(query, cancellation));
    }

    private static float Dot(float[] left, float[] right) =>
        left.Zip(right, (a, b) => a * b).Sum();
}
