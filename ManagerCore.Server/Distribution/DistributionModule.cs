namespace ManagerCore.Server.Distribution;

public static class DistributionModule
{
    public const bool Enabled = false;
    // The module is registered beside feedback. Future releases depend on Software, not Feedback.
    public static IServiceCollection AddDistributionModule(this IServiceCollection services) => services;
    public static void MapDistributionModule(this WebApplication app) { }
}
