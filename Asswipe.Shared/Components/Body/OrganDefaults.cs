namespace Asswipe.Shared.Components.Body;

/// <summary>Defaults of an organ's oxygen demand, shock sensitivity and pressure sensitivity, by kind.</summary>
public static class OrganDefaults
{
    public static float Demand(OrganKind kind) => kind switch
    {
        OrganKind.Brain => 1.0f,
        OrganKind.Heart => 0.8f,
        OrganKind.Lung => 0.5f,
        OrganKind.Liver => 0.4f,
        OrganKind.Stomach => 0.3f,
        OrganKind.Eye => 0.3f,
        _ => 0.2f
    };
    public static float Shock(OrganKind kind) => kind switch
    {
        OrganKind.Brain => 0.1f,
        OrganKind.Heart => 0.6f,
        OrganKind.Lung => 0.6f,
        OrganKind.Liver => 0.3f,
        OrganKind.Stomach => 0.3f,
        OrganKind.Eye or OrganKind.Ear => 0f,
        _ => 0.2f
    };
    public static float Pressure(OrganKind kind) => kind switch
    {
        OrganKind.Brain => 0.5f,
        OrganKind.Heart => 1.0f,
        OrganKind.Lung => 1.5f,
        OrganKind.Liver => 1.5f,
        OrganKind.Stomach => 1.2f,
        OrganKind.Eye or OrganKind.Ear => 0.5f,
        _ => 1f
    };
}

