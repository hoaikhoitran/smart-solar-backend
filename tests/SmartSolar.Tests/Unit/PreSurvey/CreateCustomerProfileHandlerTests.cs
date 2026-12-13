using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.PreSurvey.CreateCustomerProfile;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Unit.PreSurvey;

/// <summary>
/// Individual (B2C) customer profiles, 2026-12-14: a profile stores only the user and an optional note. There is no customer
/// type, company name or customer tax code.
/// </summary>
public sealed class CreateCustomerProfileHandlerTests
{
    [Fact]
    public async Task Creates_customer_profile_when_user_does_not_have_one()
    {
        await using var ctx = new PreSurveyTestContext();
        var user = await ctx.SeedUserAsync();

        var result = await ctx.CreateCustomerProfileHandler()
            .HandleAsync(new CreateCustomerProfileCommand(user.Id, "New customer"), CancellationToken.None);

        Assert.Equal(CreateCustomerProfileOutcome.Created, result.Outcome);
        var customer = await ctx.Db.Customers.SingleAsync();
        Assert.Equal(user.Id, customer.UserId);
        Assert.Equal("New customer", customer.Note);
        Assert.Equal(customer.Id, result.CustomerId);
    }

    [Fact]
    public async Task Returns_already_exists_when_user_already_has_customer_profile()
    {
        await using var ctx = new PreSurveyTestContext();
        var user = await ctx.SeedUserAsync();
        await ctx.SeedCustomerAsync(user.Id);

        var result = await ctx.CreateCustomerProfileHandler()
            .HandleAsync(new CreateCustomerProfileCommand(user.Id, "Second attempt"), CancellationToken.None);

        Assert.Equal(CreateCustomerProfileOutcome.AlreadyExists, result.Outcome);
        Assert.Null(result.CustomerId);
        var customer = await ctx.Db.Customers.SingleAsync();
        Assert.Equal("Existing customer", customer.Note);
    }

    [Fact]
    public async Task Trims_the_note_before_persisting()
    {
        await using var ctx = new PreSurveyTestContext();
        var user = await ctx.SeedUserAsync();

        await ctx.CreateCustomerProfileHandler()
            .HandleAsync(new CreateCustomerProfileCommand(user.Id, "  Important customer  "), CancellationToken.None);

        Assert.Equal("Important customer", (await ctx.Db.Customers.SingleAsync()).Note);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task Stores_a_missing_or_blank_note_as_null(string? note)
    {
        await using var ctx = new PreSurveyTestContext();
        var user = await ctx.SeedUserAsync();

        await ctx.CreateCustomerProfileHandler()
            .HandleAsync(new CreateCustomerProfileCommand(user.Id, note), CancellationToken.None);

        Assert.Null((await ctx.Db.Customers.SingleAsync()).Note);
    }
}
