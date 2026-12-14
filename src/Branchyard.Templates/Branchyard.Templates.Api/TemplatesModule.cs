using System;
using Branchyard.Templates.Application;
using Branchyard.Templates.Application.Checking;
using Branchyard.Templates.Contracts;
using Branchyard.Templates.Infrastructure;
using Eolent.Kernel.Data;
using Eolent.Kernel.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Branchyard.Templates.Api;

/// <summary>
/// The Templates module. Add it with <c>builder.AddModule(new TemplatesModule())</c>; the application's context must be given the module's model (<c>IModuleModel</c>), which this registers.
/// Map the operations with <c>endpoints.MapEolentTemplates()</c> and call <c>AddEolentListQueries()</c> for their cursors.
/// </summary>
public sealed class TemplatesModule : EolentModule
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IModuleModel, TemplateModel>());
        services.TryAddScoped<ITemplateStore, EfTemplateStore>();
        services.TryAddScoped<TemplateService>();
        services.TryAddScoped<ITemplateVersionStore, EfTemplateVersionStore>();
        services.TryAddScoped<TemplateVersionService>();
        services.TryAddScoped<TemplateVersionLookup>();
        services.TryAddSingleton(new CheckerLimits()); // the installation can register its own before the module (PRD C7).

        // Other modules use this one only through its Contracts project (ADR 0009).
        services.TryAddScoped<ITemplateLookup>(static provider => provider.GetRequiredService<TemplateService>());
        services.TryAddScoped<ITemplateVersionLookup>(static provider => provider.GetRequiredService<TemplateVersionLookup>());
    }
}
