namespace LogicMaple.Modules.Ingestion.Domain;

public static class RefreshCadence
{
    public static int Hours(string category) => category switch
    {
        "deadlines" or "scholarships" or "visa" or "fx" => 24,
        "institutions" => 24 * 30,
        _ => 24 * 7
    };

    public static bool MajorDrop(int previous, int missing) => previous > 0 && missing * 5 >= previous * 4;
}
