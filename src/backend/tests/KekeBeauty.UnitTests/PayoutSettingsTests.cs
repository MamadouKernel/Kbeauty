using FluentAssertions;
using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Billing;

namespace KekeBeauty.UnitTests;

public sealed class PayoutSettingsTests
{
    private static readonly PayoutOptions Defaults = new()
    {
        RunHour = 7,
        MinimumAmount = 2500,
        RetentionHours = 24,
        OperationsEmail = "config@example.com",
        Enabled = true,
        ApprovalThreshold = 400000,
        CollaboratorApprovalThreshold = 300000,
    };

    private static PayoutSettingsUpdate Valid(
        int runHour = 9, decimal minimum = 5000, int retention = 168, string? email = "", bool enabled = true, string? reason = "Ajustement test",
        decimal? approvalThreshold = null, decimal? collaboratorThreshold = null) =>
        new(runHour, minimum, retention, email, enabled, reason, approvalThreshold, collaboratorThreshold);

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(500000, true)]
    [InlineData(100000000, true)]
    [InlineData(100000001, false)]
    public void Approval_threshold_must_be_between_0_and_100000000_XOF(decimal threshold, bool accepted)
    {
        var error = PayoutSettingRules.Validate(Valid(approvalThreshold: threshold));

        (error is null).Should().Be(accepted);
    }

    [Fact]
    public void An_absent_approval_threshold_is_not_validated_so_the_stored_value_is_kept()
    {
        PayoutSettingRules.Validate(Valid(approvalThreshold: null)).Should().BeNull();
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(500000, true)]
    [InlineData(100000000, true)]
    [InlineData(100000001, false)]
    public void Collaborator_approval_threshold_must_be_between_0_and_100000000_XOF(decimal threshold, bool accepted)
    {
        var error = PayoutSettingRules.Validate(Valid(collaboratorThreshold: threshold));

        (error is null).Should().Be(accepted);
    }

    [Fact]
    public void An_absent_collaborator_threshold_is_not_validated_so_the_stored_value_is_kept()
    {
        PayoutSettingRules.Validate(Valid(collaboratorThreshold: null)).Should().BeNull();
    }

    [Fact]
    public void An_out_of_range_collaborator_threshold_is_refused_with_its_own_message()
    {
        var error = PayoutSettingRules.Validate(Valid(collaboratorThreshold: -1));

        error!.Message.Should().Contain("collaboratrices");
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(23, true)]
    [InlineData(24, false)]
    public void Run_hour_must_be_between_0_and_23(int runHour, bool accepted)
    {
        var error = PayoutSettingRules.Validate(Valid(runHour: runHour));

        (error is null).Should().Be(accepted);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(100000, true)]
    [InlineData(100001, false)]
    public void Minimum_amount_must_be_between_0_and_100000_XOF(decimal minimum, bool accepted)
    {
        var error = PayoutSettingRules.Validate(Valid(minimum: minimum));

        (error is null).Should().Be(accepted);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(167, false)]
    [InlineData(168, true)]
    [InlineData(720, true)]
    [InlineData(721, false)]
    public void Retention_must_be_between_168_and_720_hours_to_cover_the_dispute_window(int retention, bool accepted)
    {
        var error = PayoutSettingRules.Validate(Valid(retention: retention));

        (error is null).Should().Be(accepted);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("ops@example.com", true)]
    [InlineData("not-an-email", false)]
    [InlineData("ops@", false)]
    public void Operations_email_is_empty_or_a_valid_address(string email, bool accepted)
    {
        var error = PayoutSettingRules.Validate(Valid(email: email));

        (error is null).Should().Be(accepted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    public void A_reason_of_at_least_three_characters_is_mandatory(string? reason)
    {
        PayoutSettingRules.Validate(Valid(reason: reason)).Should().Be(AdminErrors.ReasonRequired);
    }

    [Fact]
    public void Out_of_range_values_are_refused_with_a_french_message()
    {
        var error = PayoutSettingRules.Validate(Valid(runHour: 24));

        error.Should().NotBeNull();
        error!.Code.Should().Be("validation.failed");
        error.Message.Should().Contain("comprise entre 0 et 23");
    }

    [Fact]
    public void Missing_rows_fall_back_to_the_configuration_section()
    {
        var settings = PayoutSettingRules.Resolve(new Dictionary<string, string>(), Defaults);

        settings.Should().Be(new PayoutSettingsDto(7, 2500, 24, "config@example.com", true, 400000, 300000));
    }

    [Fact]
    public void Stored_values_win_over_the_configuration()
    {
        var rows = new Dictionary<string, string>
        {
            [PayoutSettingsService.RunHourKey] = "18",
            [PayoutSettingsService.MinimumAmountKey] = "12000.5",
            [PayoutSettingsService.RetentionHoursKey] = "200",
            [PayoutSettingsService.OperationsEmailKey] = "",
            [PayoutSettingsService.EnabledKey] = bool.FalseString,
            [PayoutSettingsService.ApprovalThresholdKey] = "250000",
            [PayoutSettingsService.CollaboratorApprovalThresholdKey] = "120000",
        };

        PayoutSettingRules.Resolve(rows, Defaults).Should().Be(new PayoutSettingsDto(18, 12000.5m, 200, "", false, 250000, 120000));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("100000001")]
    [InlineData("beaucoup")]
    public void An_invalid_stored_approval_threshold_falls_back_to_the_configuration(string stored)
    {
        var rows = new Dictionary<string, string> { [PayoutSettingsService.ApprovalThresholdKey] = stored };

        PayoutSettingRules.Resolve(rows, Defaults).ApprovalThreshold.Should().Be(400000);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("100000001")]
    [InlineData("beaucoup")]
    public void An_invalid_stored_collaborator_threshold_falls_back_to_the_configuration(string stored)
    {
        var rows = new Dictionary<string, string> { [PayoutSettingsService.CollaboratorApprovalThresholdKey] = stored };

        PayoutSettingRules.Resolve(rows, Defaults).CollaboratorApprovalThreshold.Should().Be(300000);
    }

    [Fact]
    public void A_missing_approval_threshold_falls_back_to_the_default_500000_of_the_configuration()
    {
        PayoutSettingRules.Resolve(new Dictionary<string, string>(), new PayoutOptions()).ApprovalThreshold.Should().Be(500000);
    }

    [Fact]
    public void A_missing_collaborator_threshold_falls_back_to_the_default_500000_of_the_configuration()
    {
        PayoutSettingRules.Resolve(new Dictionary<string, string>(), new PayoutOptions()).CollaboratorApprovalThreshold.Should().Be(500000);
    }

    [Fact]
    public void The_two_thresholds_are_independent_when_only_one_is_stored()
    {
        var onlyEstablishments = new Dictionary<string, string> { [PayoutSettingsService.ApprovalThresholdKey] = "900000" };
        var onlyCollaborators = new Dictionary<string, string> { [PayoutSettingsService.CollaboratorApprovalThresholdKey] = "1000" };

        var establishments = PayoutSettingRules.Resolve(onlyEstablishments, Defaults);
        var collaborators = PayoutSettingRules.Resolve(onlyCollaborators, Defaults);

        establishments.ApprovalThreshold.Should().Be(900000);
        establishments.CollaboratorApprovalThreshold.Should().Be(300000, "a stored establishment threshold does not move the collaborator one");
        collaborators.ApprovalThreshold.Should().Be(400000);
        collaborators.CollaboratorApprovalThreshold.Should().Be(1000);
    }

    [Fact]
    public void An_invalid_stored_value_falls_back_to_the_configuration()
    {
        var rows = new Dictionary<string, string>
        {
            [PayoutSettingsService.RunHourKey] = "99",
            [PayoutSettingsService.MinimumAmountKey] = "beaucoup",
            [PayoutSettingsService.RetentionHoursKey] = "-5",
            [PayoutSettingsService.OperationsEmailKey] = "pas-un-mail",
        };

        PayoutSettingRules.Resolve(rows, Defaults).Should().Be(new PayoutSettingsDto(7, 2500, 24, "config@example.com", true, 400000, 300000));
    }

    [Fact]
    public void Values_are_stored_as_invariant_text()
    {
        var values = PayoutSettingRules.ToValues(new PayoutSettingsDto(9, 5000, 48, "ops@example.com", true, 300000, 200000));

        values[PayoutSettingsService.RunHourKey].Should().Be("9");
        values[PayoutSettingsService.MinimumAmountKey].Should().Be("5000");
        values[PayoutSettingsService.RetentionHoursKey].Should().Be("48");
        values[PayoutSettingsService.OperationsEmailKey].Should().Be("ops@example.com");
        values[PayoutSettingsService.EnabledKey].Should().Be("True");
        values[PayoutSettingsService.ApprovalThresholdKey].Should().Be("300000");
        values[PayoutSettingsService.CollaboratorApprovalThresholdKey].Should().Be("200000");
    }
}
