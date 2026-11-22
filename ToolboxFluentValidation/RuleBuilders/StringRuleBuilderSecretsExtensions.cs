namespace aemarcoCommons.ToolboxFluentValidation.RuleBuilders;

public static class StringRuleBuilderSecretsExtensions
{
    public static IRuleBuilderOptions<T, string?> BeConfiguredSecret<T>(
        this IRuleBuilder<T, string?> ruleBuilder)
    {
        return ruleBuilder
            .Must(text =>
                !string.IsNullOrWhiteSpace(text) &&
                text != "secret")
            .WithMessage("Secret '{PropertyName}' must be configured");
    }


}