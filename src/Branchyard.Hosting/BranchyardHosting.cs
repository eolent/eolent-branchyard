using System;
using Branchyard.Environments.Api;
using Branchyard.Sources.Api;
using Branchyard.Templates.Api;
using Eolent.Kernel.Modules;
using Microsoft.AspNetCore.Routing;

namespace Branchyard.Hosting;

/// <summary>
/// The host builder of Branchyard: the two calls that put its modules (sources, templates, environments) into an Eolent host. The platform modules Branchyard needs (identity, audit, localization, jobs, settings),
/// tenancy, authorization, the data context and its migrations stay the application's own, as for any Eolent application: a host that composes Branchyard with add-ons adds their modules next to these.
/// </summary>
public static class BranchyardHosting
{
    /// <summary>Adds the modules of Branchyard to the host's module list: <c>services.AddEolent(modules =&gt; { ...platform modules...; modules.AddBranchyard(); })</c>.</summary>
    /// <param name="modules">The module list given by <c>AddEolent</c>.</param>
    /// <returns>The same list.</returns>
    public static EolentBuilder AddBranchyard(this EolentBuilder modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        modules.AddModule(new SourcesModule());
        modules.AddModule(new TemplatesModule());
        modules.AddModule(new EnvironmentsModule());
        return modules;
    }

    /// <summary>Maps the endpoints of the modules of Branchyard: <c>app.MapBranchyard()</c>, after the platform endpoints.</summary>
    /// <param name="endpoints">The route builder (the application).</param>
    /// <returns>The same builder.</returns>
    public static IEndpointRouteBuilder MapBranchyard(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapEolentSources();
        endpoints.MapEolentTemplates();
        endpoints.MapEolentEnvironments();
        return endpoints;
    }
}
