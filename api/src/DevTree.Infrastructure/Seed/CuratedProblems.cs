namespace DevTree.Infrastructure.Seed;

public static class CuratedProblems
{
    public static string Json()
    {
        using var stream = typeof(CuratedProblems).Assembly.GetManifestResourceStream("icpc-ecpc.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
