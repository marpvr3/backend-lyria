using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Behaviors;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lyria.Application.UnitTests.Common;

public sealed class AuthorizationRegistrationTests
{
    [Fact]
    public void AddApplication_RegistersTheEvaluatorAsScoped()
    {
        var services = new ServiceCollection();
        services.AddApplication();

        ServiceDescriptor descriptor = Assert.Single(
            services, d => d.ServiceType == typeof(IPermissionEvaluator));

        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
    }

    [Fact]
    public void AddApplication_RegistersAuthorizationBeforeValidation()
    {
        var services = new ServiceCollection();
        services.AddApplication();

        int authorization = IndexOfBehavior(services, typeof(AuthorizationBehavior<,>));
        int validation = IndexOfBehavior(services, typeof(ValidationBehavior<,>));

        Assert.True(authorization >= 0, "AuthorizationBehavior no está registrado.");
        Assert.True(validation >= 0, "ValidationBehavior no está registrado.");
        Assert.True(authorization < validation);
    }

    [Fact]
    public void TheEvaluator_IsSharedWithinAScope_AndNeverAcrossScopes()
    {
        ServiceProvider provider = BuildProvider(new FakeAuthorizationReadService(), new FakeCurrentUser());

        using IServiceScope first = provider.CreateScope();
        using IServiceScope second = provider.CreateScope();

        IPermissionEvaluator inFirst = first.ServiceProvider.GetRequiredService<IPermissionEvaluator>();
        IPermissionEvaluator inFirstAgain = first.ServiceProvider.GetRequiredService<IPermissionEvaluator>();
        IPermissionEvaluator inSecond = second.ServiceProvider.GetRequiredService<IPermissionEvaluator>();

        Assert.Same(inFirst, inFirstAgain);
        Assert.NotSame(inFirst, inSecond);
    }

    [Fact]
    public async Task TheBehavior_ReusesTheEvaluationOfTheGate_WithinTheSameScope()
    {
        var reader = new FakeAuthorizationReadService();
        var currentUser = new FakeCurrentUser { UserId = UserId.New() };
        reader.SetUser(
            currentUser.UserId!.Value,
            true,
            FakeAuthorizationReadService.GlobalGrant(PermissionCodes.AdminManageUsers));
        ServiceProvider provider = BuildProvider(reader, currentUser);

        using IServiceScope scope = provider.CreateScope();
        IPermissionEvaluator gate = scope.ServiceProvider.GetRequiredService<IPermissionEvaluator>();
        await gate.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, TestContext.Current.CancellationToken);

        IPermissionEvaluator behaviorSide = scope.ServiceProvider.GetRequiredService<IPermissionEvaluator>();
        await behaviorSide.EvaluateAsync(
            new AccessRequirement(PermissionCodes.AdminManageUsers, AuthorizationTarget.Global),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, reader.GrantReads);
    }

    [Fact]
    public async Task EachScope_ReadsTheCurrentPermissions_AndKeepsItsOwnUser()
    {
        var reader = new FakeAuthorizationReadService();
        var admin = UserId.New();
        var member = UserId.New();
        reader.SetUser(admin, true, FakeAuthorizationReadService.GlobalGrant(PermissionCodes.AdminManageUsers));
        reader.SetUser(member, true);

        var users = new Dictionary<string, FakeCurrentUser>
        {
            ["a"] = new() { UserId = admin },
            ["b"] = new() { UserId = member }
        };
        ServiceProvider providerA = BuildProvider(reader, users["a"]);
        ServiceProvider providerB = BuildProvider(reader, users["b"]);

        using IServiceScope scopeA = providerA.CreateScope();
        using IServiceScope scopeB = providerB.CreateScope();

        AuthorizationOutcome forAdmin = await scopeA.ServiceProvider
            .GetRequiredService<IPermissionEvaluator>()
            .EvaluateAccessAsync(PermissionCodes.AdminManageUsers, TestContext.Current.CancellationToken);
        AuthorizationOutcome forMember = await scopeB.ServiceProvider
            .GetRequiredService<IPermissionEvaluator>()
            .EvaluateAccessAsync(PermissionCodes.AdminManageUsers, TestContext.Current.CancellationToken);

        Assert.Equal(AuthorizationOutcome.Allowed, forAdmin);
        Assert.Equal(AuthorizationOutcome.Denied, forMember);
    }

    private static int IndexOfBehavior(ServiceCollection services, Type implementation)
    {
        for (int index = 0; index < services.Count; index++)
        {
            ServiceDescriptor descriptor = services[index];

            if (descriptor.ServiceType == typeof(IPipelineBehavior<,>)
                && descriptor.ImplementationType == implementation)
            {
                return index;
            }
        }

        return -1;
    }

    private static ServiceProvider BuildProvider(
        FakeAuthorizationReadService reader,
        FakeCurrentUser currentUser)
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddSingleton<IAuthorizationReadService>(reader);
        services.AddSingleton<ICurrentUser>(currentUser);

        return services.BuildServiceProvider();
    }
}
