using Main.Core.Common;
using Main.Features.Mysql.Viewer;

namespace Main.Tests;

/// <summary>Which statements the database viewer sends at all.</summary>
public sealed class SqlGuardTests
{
    [Theory]
    [InlineData("SELECT 1", "SELECT 1")]
    [InlineData("  select * from t ; \n ;", "select * from t")]
    [InlineData("SELECT 1 -- done; DROP TABLE t\n", "SELECT 1")]
    [InlineData("-- first\nSELECT/* a\nb */1 # end", "SELECT  \n1")]
    [InlineData("(SELECT 1) UNION (SELECT 2) LIMIT 1", null)]
    [InlineData("((SELECT 1))", null)]
    [InlineData("SELECT ';DROP TABLE t', \"it''s /* no comment */\", 'a\\'; DELETE', 'b'';'", null)]
    [InlineData("SELECT `into`, `a;b`, 'INTO OUTFILE', `for update` FROM t", null)]
    [InlineData("SELECT into_date, date_into, forupdate FROM t", null)]
    [InlineData("SELECT 5--1", null)] // two minus signs, not a comment
    [InlineData("SELECT SUBSTRING('abc' FROM 1 FOR 2)", null)]
    [InlineData("SELECT /*+ NO_INDEX_MERGE(t) */ * FROM t", null)]
    [InlineData("SELECT `delete`, `drop` FROM `update`", null)]
    [InlineData("WITH a AS (SELECT 1) SELECT * FROM a", null)]
    [InlineData("WITH RECURSIVE a (n) AS (SELECT 1 UNION ALL SELECT n+1 FROM a WHERE n < 9), `b x` AS (SELECT ')') SELECT * FROM a, `b x`", null)]
    [InlineData("show create table `t`", null)]
    [InlineData("SHOW FULL PROCESSLIST", null)]
    [InlineData("DESC t", null)]
    [InlineData("DESCRIBE db.t 'na%'", null)]
    [InlineData("EXPLAIN `db`.`t` col", null)]
    [InlineData("EXPLAIN SELECT * FROM t", null)]
    [InlineData("EXPLAIN ANALYZE FORMAT=TREE WITH a AS (SELECT 1) SELECT * FROM a", null)]
    [InlineData("EXPLAIN FOR CONNECTION 5", null)]
    public void Reading_IsAllowed(string sql, string? sent) => Assert.Equal(sent ?? sql, SqlGuard.Check(sql));

    /// <summary>Also run against a real server, see MysqlViewerTests: there nothing may change even if this check were missing.</summary>
    public static readonly string[] Refused =
    [
        // plain writes, and with something in front
        "INSERT INTO t VALUES (3,'x')", "UPDATE t SET v='x'", "DELETE FROM t", "REPLACE INTO t VALUES (1,'x')", "TRUNCATE t", "DROP TABLE t",
        "/* SELECT */ DELETE FROM t", "-- SELECT\nDELETE FROM t", "# SELECT\nDELETE FROM t", "--\tSELECT\nDELETE FROM t", "\u00a0DELETE FROM t", "( DELETE FROM t )",
        // several statements
        "SELECT 1; DELETE FROM t", "SELECT 1;;DELETE FROM t", "SELECT 1;/* */DELETE FROM t", "SELECT 'a\\'; DELETE FROM t; -- '; DELETE FROM t",
        "SELECT \"a\\\"\"; DELETE FROM t", "SELECT 1 --\n; DELETE FROM t", "SELECT 1 # x\n; DELETE FROM t", "SELECT `a``b`; DELETE FROM t",
        "DELIMITER //\nDELETE FROM t//", "SELECT 1 /* a */ ; /* b */ DELETE FROM t",
        // comments that are run
        "/*!50000 DELETE FROM t */", "/*! DELETE FROM t */", "SELECT 1 /*! INTO OUTFILE '/tmp/x' */", "/*M!100000 DELETE FROM t */", "SELECT 1 /*!; DELETE FROM t */",
        // writes behind a reading word
        "WITH c AS (SELECT 1) DELETE FROM t", "WITH c AS (SELECT 1 a) UPDATE t, c SET t.v = 'x'", "WITH c AS (SELECT ') SELECT (') DELETE FROM t",
        "WITH RECURSIVE c (a) AS (SELECT 1), d AS (SELECT 2) DELETE FROM t", "WITH c AS (SELECT 1) INSERT INTO t SELECT * FROM c", "WITH DELETE FROM t",
        "EXPLAIN ANALYZE DELETE FROM t", "EXPLAIN ANALYZE UPDATE t JOIN u SET v = 1", "EXPLAIN DELETE FROM t", "DESCRIBE UPDATE t SET v = 1", "DESC INSERT INTO t VALUES (1)",
        "EXPLAIN FORMAT=TREE DELETE FROM t", "EXPLAIN ANALYZE WITH c AS (SELECT 1) DELETE FROM t", "EXPLAIN FORMAT=JSON INTO @x SELECT 1",
        // files, variables, locks
        "SELECT * FROM t INTO OUTFILE '/tmp/x'", "SELECT 1 INTO DUMPFILE '/tmp/x'", "SELECT 1 INTO @a", "SELECT * INTO OUTFILE '/tmp/x' FROM t", "SELECT 1 in\u200bto FROM t; x",
        "SELECT 1INTO OUTFILE '/tmp/x'", "SELECT 1e1INTO OUTFILE '/tmp/x'", "SELECT 1.INTO OUTFILE '/tmp/x'", "SELECT 'a'INTO/**/OUTFILE'/tmp/x'", "SELECT 1 InTo\nOuTfIlE '/tmp/x'",
        "SELECT * FROM t FOR UPDATE", "SELECT * FROM t FOR/**/UPDATE", "SELECT * FROM t FOR -- x\n UPDATE SKIP LOCKED", "SELECT * FROM t FOR SHARE", "SELECT * FROM t LOCK IN SHARE MODE",
        "SELECT * FROM t WHERE id = 1.FOR UPDATE", "WITH c AS (SELECT * FROM t FOR UPDATE) SELECT * FROM c",
        "SELECT GET_LOCK('a', 1)", "SELECT `get_lock` ('a', 1)", "SELECT 1 FROM t WHERE Get_Lock/**/('a', 1)",
        "SELECT /*+ MAX_EXECUTION_TIME(0) */ * FROM t", "SELECT /*+ SET_VAR(sql_mode='') */ 1",
        // the rest of what a server can do
        "SET GLOBAL max_connections = 1", "SET PERSIST max_connections = 1", "SET SESSION TRANSACTION READ WRITE", "SET @a = 1", "SET PASSWORD = 'x'",
        "COMMIT", "START TRANSACTION", "BEGIN", "ROLLBACK", "CALL p()", "DO SLEEP(1)", "USE mysql", "HANDLER t OPEN", "LOCK TABLES t WRITE", "UNLOCK TABLES", "FLUSH TABLES",
        "RESET MASTER", "KILL 1", "SHUTDOWN", "ANALYZE TABLE t", "OPTIMIZE TABLE t", "REPAIR TABLE t", "CHECKSUM TABLE t", "PREPARE s FROM 'DELETE FROM t'", "EXECUTE s",
        "LOAD DATA INFILE '/tmp/x' INTO TABLE t", "IMPORT TABLE FROM 'x'", "CREATE TABLE n (id int)", "ALTER TABLE t ADD c int", "GRANT ALL ON *.* TO x", "TABLE t", "VALUES ROW(1)",
        "system ls", "\\! ls", "source /tmp/x", "INSTALL PLUGIN x SONAME 'y'", "CLONE LOCAL DATA DIRECTORY '/x'", "XA START 'x'",
        // not complete
        "", " ; ", "-- only a comment", "SELECT 'open", "SELECT `open", "SELECT 1 /* open", "WITH c AS (SELECT 1", "WITH c", "EXPLAIN", "(", "SELECT 1\0; DELETE FROM t",
    ];

    public static TheoryData<string> RefusedData => new(Refused);

    [Theory]
    [MemberData(nameof(RefusedData))]
    public void Everything_Else_IsRefused(string sql) => Assert.Equal(400, Assert.Throws<ApiException>(() => SqlGuard.Check(sql)).Status);
}
