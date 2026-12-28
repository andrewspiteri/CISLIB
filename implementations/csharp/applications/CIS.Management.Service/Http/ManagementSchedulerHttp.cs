using System.Buffers;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Http;

internal static class ManagementSchedulerHttp
{
    internal static IResult Json<T>(T value, ManagementSchedulerWireLimits limits, int status = 200) where T : class
        => new Encoded(ManagementSchedulerWire.EncodeResponse(value, limits), status);

    internal static IResult Problem(HttpContext context, int status, string code, ManagementSchedulerWireLimits limits,
        ManagementOperationReference? operation = null, ManagementSchedulerOperationResult? result = null)
        => Json(new ManagementSchedulerProblem("urn:cis:management:problem:" + code, "Scheduler request could not be completed",
            status, code, CorrelationId: ManagementWire.IsScalarText(context.TraceIdentifier, 128) ? context.TraceIdentifier : null,
            Operation: operation, Result: result), limits, status);

    internal static IResult Event(HttpContext context, ManagementSchedulerEventResponse response, ManagementSchedulerWireLimits limits)
        => response.Status == 200 && response.Receipt is { } receipt ? Json(receipt, limits)
            : Problem(context, response.Status, response.Code ?? "management.scheduler.unavailable", limits);

    internal static IResult Operation(HttpContext context, ManagementSchedulerResponse response, ManagementSchedulerWireLimits limits)
    {
        if (response.Status == 200 && response.Result is { } result)
        {
            return Json(result, limits);
        }
        return Problem(context, response.Status, response.Code ?? "management.scheduler.unavailable", limits, response.Operation, response.Result);
    }

    internal static async Task<T?> Read<T>(HttpContext context, ManagementSchedulerWireLimits limits) where T : class
    {
        if (context.Request.ContentType is not { } type || type.Length > 128
            || !string.Equals(type.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
        {
            throw new BadHttpRequestException("A JSON request is required.", StatusCodes.Status415UnsupportedMediaType);
        }
        int maximum = limits.MaximumBodyBytes;
        if (context.Request.ContentLength > maximum)
        {
            throw new BadHttpRequestException("The scheduler request exceeds its byte limit.", StatusCodes.Status413PayloadTooLarge);
        }
        byte[] buffer = ArrayPool<byte>.Shared.Rent(maximum + 1);
        try
        {
            int count = 0;
            while (count <= maximum)
            {
                int read = await context.Request.Body.ReadAsync(buffer.AsMemory(count, maximum + 1 - count), context.RequestAborted);
                if (read == 0)
                {
                    return ManagementSchedulerWire.DecodeRequest<T>(buffer.AsMemory(0, count), limits);
                }
                count += read;
            }
            throw new BadHttpRequestException("The scheduler request exceeds its byte limit.", StatusCodes.Status413PayloadTooLarge);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private sealed record Encoded(byte[] Bytes, int Status) : IResult
    {
        public async Task ExecuteAsync(HttpContext context)
        {
            context.Response.StatusCode = Status;
            context.Response.ContentType = Status >= 400 ? "application/problem+json" : "application/json";
            context.Response.ContentLength = Bytes.Length;
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.Body.WriteAsync(Bytes, context.RequestAborted);
        }
    }
}
