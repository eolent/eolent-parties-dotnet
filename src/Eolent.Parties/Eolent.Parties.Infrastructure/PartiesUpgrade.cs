using System.Collections.Generic;

namespace Eolent.Parties.Infrastructure;

/// <summary>
/// The data steps of an upgrade. The module ships no migrations (the application owns them), so the application adds these statements to the migration that adds the new columns:
/// <c>foreach (var statement in PartiesUpgrade.Statements) { migrationBuilder.Sql(statement); }</c>. They run on PostgreSQL and on SQL Server, over every tenant, change nothing when repeated and
/// cannot fail on data that exists. They write no audit entry and no event.
/// </summary>
public static class PartiesUpgrade
{
    // PRD C6, the comparison form as PartyText.TaxKey builds it: the number itself when it starts with a prefix and has a digit after it, otherwise the country's prefix in front.
    private const string FillTaxKeys =
        """
        UPDATE parties_company SET "TaxKey" = CASE
            WHEN (SUBSTRING("TaxNumber", 1, 2) IN ('AT', 'BE', 'BG', 'CY', 'CZ', 'DE', 'DK', 'EE', 'EL', 'ES', 'FI', 'FR', 'HR', 'HU', 'IE', 'IT', 'LT', 'LU', 'LV', 'MT', 'NL', 'PL', 'PT', 'RO', 'SE', 'SI', 'SK', 'XI')
                    OR ("Country" = 'GB' AND SUBSTRING("TaxNumber", 1, 2) = 'GB'))
                AND SUBSTRING("TaxNumber", 3, 50) <> REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(SUBSTRING("TaxNumber", 3, 50), '0', ''), '1', ''), '2', ''), '3', ''), '4', ''), '5', ''), '6', ''), '7', ''), '8', ''), '9', '')
                THEN "TaxNumber"
            ELSE CONCAT(CASE WHEN "Country" = 'GR' THEN 'EL' ELSE "Country" END, "TaxNumber")
            END
        WHERE "TaxNumber" IS NOT NULL AND "TaxKey" IS NULL
        """;

    // The oldest company of each comparison form holds it (by creation time, then id), unless one holds it already.
    private const string FillTaxClaims =
        """
        UPDATE parties_company SET "TaxClaim" = "TaxKey"
        WHERE "TaxKey" IS NOT NULL AND "TaxClaim" IS NULL AND NOT EXISTS (
            SELECT 1 FROM parties_company other
            WHERE other."TenantId" = parties_company."TenantId" AND other."TaxKey" = parties_company."TaxKey" AND other."Id" <> parties_company."Id"
                AND (other."TaxClaim" IS NOT NULL OR other."CreatedAt" < parties_company."CreatedAt" OR (other."CreatedAt" = parties_company."CreatedAt" AND other."Id" < parties_company."Id")))
        """;

    // PRD D6: the position of the memberships of a person erased before. The answer of a membership shows the position, so the row gets a new version (the old one with a mark in front, in SQL that both databases read).
    // UpdatedAt stays: SQL Server has no current time in UTC that PostgreSQL reads too, and a time of the server's zone would be a wrong one.
    private const string ClearErasedPositions =
        """
        UPDATE parties_membership SET "Position" = NULL, "Version" = CONCAT('e-', SUBSTRING("Version", 1, 62))
        WHERE "Position" IS NOT NULL AND EXISTS (
            SELECT 1 FROM parties_person person
            WHERE person."TenantId" = parties_membership."TenantId" AND person."Id" = parties_membership."PersonId" AND person."ErasedAt" IS NOT NULL)
        """;

    /// <summary>The statements, in the order they run.</summary>
    public static IReadOnlyList<string> Statements { get; } = [FillTaxKeys, FillTaxClaims, ClearErasedPositions];
}
