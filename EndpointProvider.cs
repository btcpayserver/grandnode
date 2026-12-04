using Grand.Infrastructure.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Payments.BTCPayServer
{
    public class EndpointProvider : IEndpointProvider
    {
        public void RegisterEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
        {
            endpointRouteBuilder.MapControllerRoute("Plugin.PaymentBTCPayServer",
                 "Plugins/PaymentBTCPayServer/PaymentInfo",
                 new { controller = "PaymentBTCPayServer", action = "PaymentInfo", area = "" }
            );

            // webhook from BTCPay
            endpointRouteBuilder.MapControllerRoute("Plugin.PaymentBTCPayServer.WebHook",
                 "PaymentBTCPayServer/Process",
                 new { controller = "PaymentBTCPayServer", action = "Process", area = "" }
            );

            // landing page of the automatic configuration flow (BTCPay posts
            // the credentials here after the merchant authorizes)
            endpointRouteBuilder.MapControllerRoute("Plugin.PaymentBTCPayConfig.GetAutomaticApiKeyConfig",
                 "PaymentBTCPayConfig/GetAutomaticApiKeyConfig",
                 new { controller = "PaymentBTCPayConfig", action = "GetAutomaticApiKeyConfig", area = "" }
            );
        }
        public int Priority => 0;

    }
}
