using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Templates.Application;
using Branchyard.Templates.Application.Checking;
using Branchyard.Templates.Domain;
using Eolent.Kernel.Data;
using Microsoft.EntityFrameworkCore;

namespace Branchyard.Templates.Infrastructure;

/// <summary>The tables of the module (ERD sections 2 and 3). Every unique key and every foreign key inside the module includes the tenant; there is no foreign key to another module (ADR 0009).</summary>
public sealed class TemplateModel : IModuleModel
{
    /// <inheritdoc />
    public void Configure(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<Template>(e =>
        {
            e.ToTable("templates_templates", t => t.HasCheckConstraint("ck_templates_templates_status", "\"Status\" in ('active','deactivated')"));
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.Id).ValueGeneratedNever();
            e.Property(static x => x.Name).HasMaxLength(TemplateLimits.Name).IsRequired();
            e.Property(static x => x.NameKey).HasMaxLength(TemplateLimits.Name).IsRequired();
            e.Property(static x => x.Description).HasMaxLength(TemplateLimits.Description);
            e.Property(static x => x.Status).HasMaxLength(50).IsRequired();
            e.Ignore(static x => x.IsActive);
            e.HasIndex(static x => new { x.TenantId, x.NameKey }).IsUnique();
            e.HasIndex(static x => new { x.TenantId, x.CreatedAt });
        });

        ConfigureVersions(modelBuilder);

        modelBuilder.Entity<HostName>(e =>
        {
            e.ToTable("templates_host_names", t => t.HasCheckConstraint("ck_templates_host_names_position", "\"Position\" >= 0"));
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.Id).ValueGeneratedNever();
            e.Property(static x => x.Name).HasMaxLength(TemplateLimits.HostName).IsRequired();
            e.HasOne<Template>().WithMany(static t => t.HostNames).HasForeignKey(static x => new { x.TenantId, x.TemplateId }).HasPrincipalKey(static t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(static x => new { x.TenantId, x.Name }).IsUnique(); // PRD C9: one name never belongs to two templates, nor twice to one.
            e.HasIndex(static x => new { x.TenantId, x.TemplateId, x.Position });
        });
    }

    private static void ConfigureVersions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TemplateVersion>(e =>
        {
            e.ToTable("templates_versions", t =>
            {
                t.HasCheckConstraint("ck_templates_versions_state", "\"State\" in ('draft','published','retired')");
                t.HasCheckConstraint("ck_templates_versions_frozen", "(\"State\" = 'draft' and \"Number\" is null and \"DefinitionDigest\" is null and \"PublishedAt\" is null) or (\"State\" <> 'draft' and \"Number\" is not null and \"DefinitionDigest\" is not null and \"PublishedAt\" is not null)");
                t.HasCheckConstraint("ck_templates_versions_retired", "(\"State\" = 'retired') = (\"RetiredAt\" is not null)");
                t.HasCheckConstraint("ck_templates_versions_database", "\"State\" = 'draft' or \"DatabaseEngine\" is not null");
                t.HasCheckConstraint("ck_templates_versions_errors", "\"State\" = 'draft' or \"ErrorCount\" = 0");
            });
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.Id).ValueGeneratedNever();
            e.Property(static x => x.State).HasMaxLength(20).IsRequired();
            e.Property(static x => x.DefinitionText).IsRequired(); // unbounded: the 65,000 characters of PRD C10 are counted by the checker, not by the column.
            e.Property(static x => x.DefinitionDigest).HasMaxLength(64);
            e.Property(static x => x.DatabaseEngine).HasMaxLength(20);
            e.Property(static x => x.DatabaseNamePattern).HasMaxLength(TemplateLanguage.DatabaseNameLength);
            e.Ignore(static x => x.IsDraft);
            e.HasOne<Template>().WithMany().HasForeignKey(static x => new { x.TenantId, x.TemplateId }).HasPrincipalKey(static t => new { t.TenantId, t.Id }).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(static x => new { x.TenantId, x.TemplateId, x.Number }).IsUnique().HasFilter("\"Number\" is not null").HasDatabaseName("ux_templates_versions_number");
            e.HasIndex(static x => new { x.TenantId, x.TemplateId }).IsUnique().HasFilter("\"State\" = 'draft'").HasDatabaseName("ux_templates_versions_draft"); // PRD V2
        });

        modelBuilder.Entity<Component>(e =>
        {
            e.ToTable("templates_components", t =>
            {
                t.HasCheckConstraint("ck_templates_components_kind", "\"Kind\" in ('build','image')");
                t.HasCheckConstraint("ck_templates_components_source", "(\"Kind\" = 'build') = (\"ProjectKey\" is not null) and (\"Kind\" = 'image') = (\"Image\" is not null)");
                t.HasCheckConstraint("ck_templates_components_exposed", "not \"IsExposed\" or (\"Port\" is not null and not \"IsOneTime\")");
                t.HasCheckConstraint("ck_templates_components_position", "\"Position\" >= 0");
            });
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.Id).ValueGeneratedNever();
            e.Property(static x => x.Name).HasMaxLength(TemplateLanguage.ComponentNameLength).IsRequired();
            e.Property(static x => x.Kind).HasMaxLength(10).IsRequired();
            e.Property(static x => x.ProjectKey).HasMaxLength(TemplateLanguage.ProjectKeyLength);
            e.Property(static x => x.Image).HasMaxLength(TemplateLanguage.PathLength);
            e.Property(static x => x.Dockerfile).HasMaxLength(TemplateLanguage.PathLength);
            e.Property(static x => x.BuildContext).HasMaxLength(TemplateLanguage.PathLength);
            e.Property(static x => x.Command).HasMaxLength(TemplateLanguage.CommandLength);
            e.Property(static x => x.CpuLimit).HasPrecision(4, 2);
            e.HasOne<TemplateVersion>().WithMany(static v => v.Components).HasForeignKey(static x => new { x.TenantId, x.VersionId }).HasPrincipalKey(static v => new { v.TenantId, v.Id }).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(static x => new { x.TenantId, x.VersionId, x.Name }).IsUnique(); // PRD C1
            e.HasIndex(static x => new { x.TenantId, x.ProjectId }); // which templates use a project
        });

        modelBuilder.Entity<ComponentSetting>(e =>
        {
            e.ToTable("templates_component_settings");
            e.HasKey(static x => x.Id);
            e.Property(static x => x.Id).ValueGeneratedNever();
            e.Property(static x => x.Name).HasMaxLength(TemplateLanguage.EnvironmentNameLength).IsRequired();
            e.Property(static x => x.ValueTemplate).HasMaxLength(TemplateLanguage.EnvironmentValueLength).IsRequired();
            e.HasOne<Component>().WithMany(static c => c.Settings).HasForeignKey(static x => new { x.TenantId, x.ComponentId }).HasPrincipalKey(static c => new { c.TenantId, c.Id }).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(static x => new { x.TenantId, x.ComponentId, x.Name }).IsUnique();
        });

        modelBuilder.Entity<ComponentWait>(e =>
        {
            e.ToTable("templates_component_waits", t => t.HasCheckConstraint("ck_templates_component_waits_self", "\"ComponentId\" <> \"WaitsForId\""));
            e.HasKey(static x => x.Id);
            e.Property(static x => x.Id).ValueGeneratedNever();
            e.HasOne<Component>().WithMany(static c => c.Waits).HasForeignKey(static x => new { x.TenantId, x.ComponentId }).HasPrincipalKey(static c => new { c.TenantId, c.Id }).OnDelete(DeleteBehavior.Cascade);
            // Both keys cascade: removing a component removes the waits of it and for it. (SQL Server refuses two cascading paths to one table; the migrations of this application are PostgreSQL only, see the build journal.)
            e.HasOne<Component>().WithMany().HasForeignKey(static x => new { x.TenantId, x.WaitsForId }).HasPrincipalKey(static c => new { c.TenantId, c.Id }).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(static x => new { x.TenantId, x.ComponentId, x.WaitsForId }).IsUnique();
        });
    }
}

/// <summary>Versions and their parsed components through the application's context.</summary>
public sealed class EfTemplateVersionStore : ITemplateVersionStore
{
    private readonly EolentDbContext _context;

    /// <summary>Creates the store; it lives as long as the request.</summary>
    public EfTemplateVersionStore(EolentDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    private IQueryable<TemplateVersion> WithComponents() => _context.Set<TemplateVersion>()
        .Include(static v => v.Components).ThenInclude(static c => c.Settings)
        .Include(static v => v.Components).ThenInclude(static c => c.Waits)
        .AsSplitQuery();

    /// <inheritdoc />
    public Task<TemplateVersion?> GetAsync(Guid id, CancellationToken cancellationToken)
        => WithComponents().SingleOrDefaultAsync(v => v.Id == id, cancellationToken);

    /// <inheritdoc />
    public async Task<int> LastNumberAsync(Guid templateId, CancellationToken cancellationToken)
        => await _context.Set<TemplateVersion>().Where(v => v.TemplateId == templateId).MaxAsync(static v => v.Number, cancellationToken).ConfigureAwait(false) ?? 0;

    /// <inheritdoc />
    public Task<TemplateVersion?> FindDraftAsync(Guid templateId, CancellationToken cancellationToken)
        => WithComponents().SingleOrDefaultAsync(v => v.TemplateId == templateId && v.State == VersionState.Draft, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<TemplateVersion>> ListAsync(Guid templateId, int limit, CancellationToken cancellationToken)
        => await _context.Set<TemplateVersion>().AsNoTracking()
            .Where(v => v.TemplateId == templateId)
            .OrderBy(static v => v.State == VersionState.Draft ? 0 : 1).ThenByDescending(static v => v.Number).ThenByDescending(static v => v.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<TemplateVersion?> FindFrozenAsync(Guid id, CancellationToken cancellationToken)
        => WithComponents().AsNoTracking().SingleOrDefaultAsync(v => v.Id == id && v.State != VersionState.Draft, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<TemplateVersion>> ListPublishedAsync(Guid templateId, int limit, CancellationToken cancellationToken)
        => await WithComponents().AsNoTracking()
            .Where(v => v.TemplateId == templateId && v.State == VersionState.Published)
            .OrderByDescending(static v => v.Number)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(TemplateVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        _context.Set<TemplateVersion>().Add(version);
    }

    /// <inheritdoc />
    public void Remove(TemplateVersion draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        _context.Set<TemplateVersion>().Remove(draft);
    }
}

/// <summary>Templates through the application's context: the tenant filter of the data layer decides what exists.</summary>
public sealed class EfTemplateStore : ITemplateStore
{
    private readonly EolentDbContext _context;

    /// <summary>Creates the store; it lives as long as the request.</summary>
    public EfTemplateStore(EolentDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    /// <inheritdoc />
    public Task<Template?> GetAsync(Guid id, CancellationToken cancellationToken)
        => _context.Set<Template>().Include(static e => e.HostNames).SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Template>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var wanted = ids.ToList();
        return await _context.Set<Template>().AsNoTracking().Include(static e => e.HostNames).Where(e => wanted.Contains(e.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Template>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);

        // Lower case on both sides: typing "shop" finds "Web Shop" (a plain Contains is case-sensitive on PostgreSQL). ToLower() becomes lower() in SQL on both products; the analyzers' preferred overloads are not translated.
        var needle = text.ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862
        return await _context.Set<Template>().AsNoTracking().Include(static e => e.HostNames)
            .Where(e => e.Name.ToLower().Contains(needle))
            .OrderBy(static e => e.Name).ThenBy(static e => e.Id)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
#pragma warning restore CA1304, CA1311, CA1862
    }

    /// <inheritdoc />
    public Task<Template?> FindByNameKeyAsync(string nameKey, Guid? exceptId, CancellationToken cancellationToken)
        => _context.Set<Template>().AsNoTracking().Where(e => e.NameKey == nameKey && (exceptId == null || e.Id != exceptId)).FirstOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, Guid>> FindHostNameOwnersAsync(IReadOnlyCollection<string> names, Guid? exceptTemplateId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        var wanted = names.ToList();
        var rows = await _context.Set<HostName>().AsNoTracking()
            .Where(h => wanted.Contains(h.Name) && (exceptTemplateId == null || h.TemplateId != exceptTemplateId))
            .Select(static h => new { h.Name, h.TemplateId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.ToDictionary(static r => r.Name, static r => r.TemplateId, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>?> GetHostNamesAsync(Guid templateId, CancellationToken cancellationToken)
    {
        if (!await _context.Set<Template>().AsNoTracking().AnyAsync(t => t.Id == templateId, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return await _context.Set<HostName>().AsNoTracking().Where(h => h.TemplateId == templateId).OrderBy(static h => h.Position).Select(static h => h.Name).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<TemplatePage> ListAsync(int limit, TemplatePosition? after, CancellationToken cancellationToken)
    {
        // Keyset paging: stable under inserts, no offset to skip. The id breaks ties between items of the same instant.
        var items = _context.Set<Template>().AsNoTracking().Include(static e => e.HostNames).AsQueryable();
        if (after is not null)
        {
            var (at, id) = (after.CreatedAt, after.Id);
            items = items.Where(e => e.CreatedAt < at || (e.CreatedAt == at && e.Id.CompareTo(id) < 0));
        }

        var rows = await items.OrderByDescending(static e => e.CreatedAt).ThenByDescending(static e => e.Id).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new TemplatePage(rows.Take(limit).ToList(), rows.Count > limit);
    }

    /// <inheritdoc />
    public Task<int> CountAsync(CancellationToken cancellationToken) => _context.Set<Template>().CountAsync(cancellationToken);

    /// <inheritdoc />
    public void Add(Template entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        _context.Set<Template>().Add(entity);
    }
}
