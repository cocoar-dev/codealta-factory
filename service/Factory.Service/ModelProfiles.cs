using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

// The model profiles of this computer: a name for a model or a tier with a reasoning effort.
// A workflow names the profile, so the same workflow runs with other models elsewhere.
public sealed class ModelProfiles(FactoryStore store)
{
    private static Message M(string de, string en) => new(de, en);

    public async Task<ModelProfile[]> List()
    {
        await using var db = store.Open();
        return (await db.ModelProfiles.AsNoTracking().ToListAsync()).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(p => new ModelProfile(p.Name, p.Model, p.Tier, p.Reasoning)).ToArray();
    }

    public async Task<IReadOnlySet<string>> Names() => (await List()).Select(p => p.Name).ToHashSet();

    public async Task<ModelProfile?> Find(string name) => (await List()).FirstOrDefault(p => p.Name == name);

    public async Task<ModelProfile[]> Save(ModelProfile profile, string? previous)
    {
        static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        profile = new ModelProfile(profile.Name?.Trim() ?? "", Optional(profile.Model), Optional(profile.Tier), Optional(profile.Reasoning));
        if (profile.Name.Length == 0) throw new FactoryException(M("Dem Modellprofil einen Namen geben.", "Give the model profile a name."));
        if ((profile.Model == null) == (profile.Tier == null))
            throw new FactoryException(M("Genau ein Modell oder einen Tier wählen.", "Choose exactly one model or tier."));
        if (profile.Model != null && !WorkflowDefinition.IsModel(profile.Model))
            throw new FactoryException(M("Das Modell als provider:modell angeben. Der Reasoning-Aufwand steht für sich.", "Name the model as provider:model. The reasoning effort is given on its own."));
        if (profile.Tier != null && !WorkflowDefinition.Tiers.Contains(profile.Tier))
            throw new FactoryException(M("Der Tier ist quick, standard oder complex.", "The tier is quick, standard or complex."));
        if (profile.Reasoning != null && !WorkflowDefinition.Efforts.Contains(profile.Reasoning))
            throw new FactoryException(M($"Unbekannter Reasoning-Aufwand '{profile.Reasoning}'.", $"Unknown reasoning effort '{profile.Reasoning}'."));
        await using (var db = store.Open())
        {
            var key = string.IsNullOrWhiteSpace(previous) ? profile.Name : previous;
            if (key != profile.Name && await db.ModelProfiles.AnyAsync(p => p.Name == profile.Name))
                throw new FactoryException(M($"Ein Modellprofil '{profile.Name}' gibt es schon.", $"There is a model profile '{profile.Name}' already."));
            if (await db.ModelProfiles.FindAsync(key) is { } old) db.ModelProfiles.Remove(old);
            db.ModelProfiles.Add(new ModelProfileRow { Name = profile.Name, Model = profile.Model, Tier = profile.Tier, Reasoning = profile.Reasoning });
            await db.SaveChangesAsync();
        }
        return await List();
    }

    public async Task<ModelProfile[]> Delete(string name)
    {
        await using (var db = store.Open())
        {
            if (await db.ModelProfiles.FindAsync(name) is { } row) db.ModelProfiles.Remove(row);
            await db.SaveChangesAsync();
        }
        return await List();
    }
}
