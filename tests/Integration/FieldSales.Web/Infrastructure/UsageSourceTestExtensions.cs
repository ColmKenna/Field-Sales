using FieldSales.ReferenceData;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Web.Tests;

internal static class UsageSourceTestExtensions
{
    public static void RemoveUsageSources(this IServiceCollection services, object? serviceKey, Func<IReferenceUsageSource, bool> predicate)
    {
        ServiceDescriptor[] candidates = services.Where(descriptor =>
            descriptor.ServiceType == typeof(IReferenceUsageSource)
            && (serviceKey is null
                ? !descriptor.IsKeyedService
                : descriptor.IsKeyedService && Equals(descriptor.ServiceKey, serviceKey))).ToArray();
        if (candidates.Length == 0) return;

        using ServiceProvider provider = services.BuildServiceProvider();
        using IServiceScope scope = provider.CreateScope();
        foreach (ServiceDescriptor descriptor in candidates)
        {
            IReferenceUsageSource? source = Resolve(scope.ServiceProvider, descriptor);
            if (source is not null && predicate(source))
                services.Remove(descriptor);
        }
    }

    private static IReferenceUsageSource? Resolve(IServiceProvider services, ServiceDescriptor descriptor) =>
        descriptor.IsKeyedService
            ? descriptor.KeyedImplementationInstance as IReferenceUsageSource
                ?? (descriptor.KeyedImplementationFactory is not null
                    ? descriptor.KeyedImplementationFactory(services, descriptor.ServiceKey) as IReferenceUsageSource
                    : descriptor.KeyedImplementationType is not null
                        ? ActivatorUtilities.CreateInstance(services, descriptor.KeyedImplementationType) as IReferenceUsageSource
                        : null)
            : descriptor.ImplementationInstance as IReferenceUsageSource
                ?? (descriptor.ImplementationFactory is not null
                    ? descriptor.ImplementationFactory(services) as IReferenceUsageSource
                    : descriptor.ImplementationType is not null
                        ? ActivatorUtilities.CreateInstance(services, descriptor.ImplementationType) as IReferenceUsageSource
                        : null);
}
