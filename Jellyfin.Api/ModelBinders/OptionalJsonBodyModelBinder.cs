using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Options;

namespace Jellyfin.Api.ModelBinders;

/// <summary>
/// Binds an optional JSON request body to an endpoint that also accepts the same values from the query string.
/// </summary>
/// <remarks>
/// Endpoints that historically only read the query string ignored any request body. To stay compatible with those clients:
/// <list type="bullet">
/// <item><description>A missing, empty or non-JSON body binds to <c>null</c> instead of producing a 415 or 400 response.</description></item>
/// <item><description>A JSON body that cannot be parsed is ignored when the request also carries one of the endpoint's query parameters.</description></item>
/// </list>
/// </remarks>
public class OptionalJsonBodyModelBinder : IModelBinder
{
    private readonly JsonSerializerOptions _jsonSerializerOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="OptionalJsonBodyModelBinder"/> class.
    /// </summary>
    /// <param name="jsonOptions">The MVC JSON options, so the body is read the same way as with <see cref="FromBodyAttribute"/>.</param>
    public OptionalJsonBodyModelBinder(IOptions<JsonOptions> jsonOptions)
    {
        _jsonSerializerOptions = jsonOptions.Value.JsonSerializerOptions;
    }

    /// <inheritdoc />
    public async Task BindModelAsync(ModelBindingContext bindingContext)
    {
        var request = bindingContext.HttpContext.Request;
        if (!request.HasJsonContentType())
        {
            bindingContext.Result = ModelBindingResult.Success(null);
            return;
        }

        var cancellationToken = bindingContext.HttpContext.RequestAborted;
        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (buffer.Length == 0)
        {
            bindingContext.Result = ModelBindingResult.Success(null);
            return;
        }

        buffer.Position = 0;
        try
        {
            var model = await JsonSerializer.DeserializeAsync(buffer, bindingContext.ModelType, _jsonSerializerOptions, cancellationToken).ConfigureAwait(false);
            bindingContext.Result = ModelBindingResult.Success(model);
        }
        catch (JsonException ex)
        {
            if (HasQueryParameters(bindingContext))
            {
                bindingContext.Result = ModelBindingResult.Success(null);
                return;
            }

            bindingContext.ModelState.TryAddModelError(bindingContext.ModelName, ex.Message);
            bindingContext.Result = ModelBindingResult.Failed();
        }
    }

    private static bool HasQueryParameters(ModelBindingContext bindingContext)
    {
        var query = bindingContext.HttpContext.Request.Query;
        return bindingContext.ActionContext.ActionDescriptor.Parameters
            .Any(p => p.BindingInfo?.BindingSource == BindingSource.Query && query.ContainsKey(p.Name));
    }
}
