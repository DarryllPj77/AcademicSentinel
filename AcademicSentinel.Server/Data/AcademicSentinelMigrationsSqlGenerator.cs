using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.Internal;
using Npgsql.EntityFrameworkCore.PostgreSQL.Migrations;

namespace AcademicSentinel.Server.Data;

/// <summary>
/// Preserves published migrations while allowing databases to cross the historical
/// AddIsLoggedInFlag migration, which drops the archive index before it is created.
/// </summary>
public sealed class AcademicSentinelMigrationsSqlGenerator : NpgsqlMigrationsSqlGenerator
{
    // Npgsql's SQL generator requires this provider-internal options interface.
#pragma warning disable EF1001
    public AcademicSentinelMigrationsSqlGenerator(
        MigrationsSqlGeneratorDependencies dependencies,
        INpgsqlSingletonOptions npgsqlSingletonOptions)
        : base(dependencies, npgsqlSingletonOptions)
    {
    }
#pragma warning restore EF1001

    protected override void Generate(
        DropIndexOperation operation,
        IModel? model,
        MigrationCommandListBuilder builder,
        bool terminate = true)
    {
        if (operation.Table != "ExamSessions" || operation.Name != "IX_ExamSessions_DeletedAt")
        {
            base.Generate(operation, model, builder, terminate);
            return;
        }

        // The later AddSoftDeleteToExamSessions migration creates this index.
        // All other migration operations retain the provider's normal validation.
        builder.Append("DROP INDEX IF EXISTS ")
            .Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(operation.Name, operation.Schema));

        if (terminate)
        {
            builder.AppendLine(Dependencies.SqlGenerationHelper.StatementTerminator);
            EndStatement(builder);
        }
    }
}
