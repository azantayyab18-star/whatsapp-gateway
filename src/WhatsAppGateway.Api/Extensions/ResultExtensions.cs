using Microsoft.AspNetCore.Mvc;
using WhatsAppGateway.Application.Common;

namespace WhatsAppGateway.Api.Extensions;

// Converts Result<T> from the Application layer into a consistent HTTP response
// so controllers stay thin and never build error JSON by hand.
public static class ResultExtensions
{
    // successStatusCode defaults to 200 (existing behavior, unchanged for any
    // caller that doesn't specify one). Controllers pass 201 for creation and
    // 204 for deletion, per Phase 5's Result<T>-to-HTTP mapping — the error
    // side is untouched, since AppError.HttpStatus already carries the right
    // code for every failure case (404/409/400/401/403/429/503/500).
    public static IActionResult ToActionResult<T>(this Result<T> result, int successStatusCode = 200)
    {
        if (result.IsSuccess)
        {
            if (successStatusCode == 204)
            {
                return new NoContentResult();
            }

            return new ObjectResult(new { success = true, data = result.Value }) { StatusCode = successStatusCode };
        }

        var error = result.Error!;
        return new ObjectResult(new { success = false, error = new { code = error.Code, message = error.Message } })
        {
            StatusCode = error.HttpStatus
        };
    }
}
