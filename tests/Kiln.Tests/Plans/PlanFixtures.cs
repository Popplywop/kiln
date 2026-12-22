using Kiln.Data.Plans;

namespace Kiln.Tests.Plans;

/// <summary>Plans captured from a local SQL Server 2025 running AdventureWorks2022; small enough to keep in the repository.</summary>
internal static class PlanFixtures
{
    public static string Xml(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Plans", "Fixtures", name + ".sqlplan"));

    public static PlanDocument Load(string name) => ShowPlanParser.Parse(Xml(name));

    public static PlanStatement Statement(string name) => Load(name).Statements.Single();
}
