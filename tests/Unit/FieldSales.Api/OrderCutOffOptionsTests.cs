using FieldSales.Api.Ordering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.Tests;

// WI-067 (T-7.1.1) increment 2: the cut-off for each weekday is a validated server setting (MI-05, BR-NEW-009 rule 4).
[Trait("Category", "Unit")]
public sealed class OrderCutOffOptionsTests
{
    [Fact]
    public void Should_ReadTheCompanySchedule_When_TheApiIsConfiguredAsShipped()
    {
        OrderCutOffSchedule schedule = ScheduleFrom(new Dictionary<string, string?>());

        Assert.Equal(TimeZoneInfo.FindSystemTimeZoneById("Europe/Dublin"), schedule.TimeZone);
        Assert.Equal(new Dictionary<DayOfWeek, TimeOnly>
        {
            [DayOfWeek.Monday] = new(16, 0), [DayOfWeek.Tuesday] = new(16, 0), [DayOfWeek.Wednesday] = new(16, 0),
            [DayOfWeek.Thursday] = new(16, 0), [DayOfWeek.Friday] = new(13, 0)
        }, schedule.Days);
    }

    [Fact]
    public void Should_GiveEachDayItsOwnTimeOrNone_When_AnEnvironmentOverridesTheShippedDays()
    {
        OrderCutOffSchedule schedule = ScheduleFrom(new Dictionary<string, string?>
        {
            ["OrderCutOff:Days:Thursday"] = "17:00", ["OrderCutOff:Days:Friday"] = "", ["OrderCutOff:Days:sunday"] = " 01:30 "
        });

        Assert.Equal(new TimeOnly(17, 0), schedule.Days[DayOfWeek.Thursday]);
        Assert.False(schedule.Days.ContainsKey(DayOfWeek.Friday));
        Assert.Equal(new TimeOnly(1, 30), schedule.Days[DayOfWeek.Sunday]);
        Assert.False(schedule.Days.ContainsKey(DayOfWeek.Saturday));
    }

    [Theory]
    [InlineData("OrderCutOff:TimeZone", "", "OrderCutOff:TimeZone is required")]
    [InlineData("OrderCutOff:TimeZone", "Europe/Atlantis", "OrderCutOff:TimeZone 'Europe/Atlantis'")]
    [InlineData("OrderCutOff:Days:Funday", "16:00", "OrderCutOff:Days:Funday is not a day of the week")]
    [InlineData("OrderCutOff:Days:1", "16:00", "OrderCutOff:Days:1 is not a day of the week")]
    [InlineData("OrderCutOff:Days:Monday", "4pm", "OrderCutOff:Days:Monday must be a time of day as HH:mm")]
    [InlineData("OrderCutOff:Days:Monday", "16:00:30", "OrderCutOff:Days:Monday must be a time of day as HH:mm")]
    [InlineData("OrderCutOff:Days:Monday", "24:00", "OrderCutOff:Days:Monday must be a time of day as HH:mm")]
    [InlineData("OrderCutOff:Days:Monday", "6:00", "OrderCutOff:Days:Monday must be a time of day as HH:mm")]
    public void Should_RefuseToStart_When_TheScheduleCannotBeRead(string key, string value, string expected)
    {
        OptionsValidationException error = Assert.Throws<OptionsValidationException>(
            () => ScheduleFrom(new Dictionary<string, string?> { [key] = value }));

        Assert.Contains(error.Failures, failure => failure.StartsWith(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Should_RefuseToStart_When_NoDayHasACutOff()
    {
        OptionsValidationException error = Assert.Throws<OptionsValidationException>(() => ScheduleFrom(new Dictionary<string, string?>
        {
            ["OrderCutOff:Days:Monday"] = "", ["OrderCutOff:Days:Tuesday"] = "", ["OrderCutOff:Days:Wednesday"] = "",
            ["OrderCutOff:Days:Thursday"] = "", ["OrderCutOff:Days:Friday"] = ""
        }));

        Assert.Equal("OrderCutOff:Days must give at least one day a cut-off, or orders would never be accepted.", Assert.Single(error.Failures));
    }

    // Binds and validates as the API does: its shipped appsettings.json, then the given overrides.
    private static OrderCutOffSchedule ScheduleFrom(IDictionary<string, string?> overrides)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false)
            .AddInMemoryCollection(overrides).Build();
        ServiceCollection services = new();
        services.AddOptions<OrderCutOffOptions>().Bind(configuration.GetSection(OrderCutOffOptions.Section));
        services.AddSingleton<IValidateOptions<OrderCutOffOptions>, OrderCutOffOptionsValidator>();
        using ServiceProvider provider = services.BuildServiceProvider();
        OrderCutOffOptions options = provider.GetRequiredService<IOptions<OrderCutOffOptions>>().Value;
        return OrderCutOffSchedule.From(options, out _)!;
    }
}
