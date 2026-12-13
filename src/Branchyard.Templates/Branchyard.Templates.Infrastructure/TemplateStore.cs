using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Templates.Application;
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
