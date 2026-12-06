using System;
using Jellyfin.Api.ModelBinders;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Jellyfin.Api.Attributes;

/// <summary>
/// Binds a parameter from an optional JSON request body using <see cref="OptionalJsonBodyModelBinder"/>.
/// Unlike <c>[FromBody]</c>, a missing, empty or non-JSON body binds to <c>null</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class FromOptionalJsonBodyAttribute : Attribute, IBinderTypeProviderMetadata
{
    /// <inheritdoc />
    public BindingSource BindingSource => BindingSource.Body;

    /// <inheritdoc />
    public Type BinderType => typeof(OptionalJsonBodyModelBinder);
}
