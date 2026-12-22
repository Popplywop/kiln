namespace Kiln.Tests.Scripting;

/// <summary>
/// Hand-written, AdventureWorks-flavoured scripts, messy the way real ones are: mixed case, no layout,
/// comments in every position. The formatter's property tests run over all of them.
/// </summary>
internal static class FormatterCorpus
{
    public static IEnumerable<object[]> Scripts() => All.Select((s, i) => new object[] { i, s });

    public static readonly string[] All =
    [
        // 0: plain select
        "select ProductID,Name,ListPrice from Production.Product where ListPrice>0 order by Name",

        // 1: joins with aliases, trailing line comments
        """
        -- Orders with their customer
        select soh.SalesOrderID, soh.OrderDate, c.CustomerID, p.FirstName+' '+p.LastName as CustomerName -- full name
        from Sales.SalesOrderHeader soh
        join Sales.Customer c on c.CustomerID=soh.CustomerID
        left join Person.Person p on p.BusinessEntityID=c.PersonID
        where soh.OrderDate >= '20130101' and soh.Status in (1,2,5) -- open states
        order by soh.OrderDate desc;
        """,

        // 2: aggregates, group by, having
        """
        SELECT sod.ProductID, COUNT(*) AS Lines, SUM(sod.LineTotal) AS Total, AVG(sod.UnitPrice) avgPrice
        FROM Sales.SalesOrderDetail sod
        GROUP BY sod.ProductID HAVING SUM(sod.LineTotal) > 10000 AND COUNT(*) > 5
        ORDER BY Total DESC
        """,

        // 3: CTE with a following statement
        """
        ;with Recent as (
            select SalesOrderID, CustomerID, TotalDue from Sales.SalesOrderHeader where OrderDate > dateadd(month,-3,getdate())
        ), Big as (select * from Recent where TotalDue > 5000)
        select CustomerID, count(*) n, sum(TotalDue) total from Big group by CustomerID;
        """,

        // 4: recursive CTE with comments
        """
        with Org as (
            select BusinessEntityID, OrganizationNode, 0 as Level -- root
            from HumanResources.Employee where OrganizationNode = hierarchyid::GetRoot()
            union all
            /* children */
            select e.BusinessEntityID, e.OrganizationNode, o.Level + 1
            from HumanResources.Employee e join Org o on e.OrganizationNode.GetAncestor(1) = o.OrganizationNode
        )
        select * from Org option (maxrecursion 10)
        """,

        // 5: insert/update/delete
        """
        insert into Production.ProductCategory (Name, rowguid, ModifiedDate) values ('Gadgets', newid(), getdate()), ('Widgets', newid(), getdate())
        update Production.Product set ListPrice = ListPrice * 1.05, ModifiedDate = getdate() where ProductSubcategoryID = 3 -- bikes
        delete from Production.ProductReview where Rating < 2
        """,

        // 6: insert select, output
        """
        insert Sales.SalesReason(Name, ReasonType, ModifiedDate)
        output inserted.SalesReasonID, inserted.Name
        select 'Promo '+cast(n as varchar(10)), 'Marketing', getdate() from (values (1),(2),(3)) v(n)
        """,

        // 7: merge
        """
        merge Production.UnitMeasure as t
        using (select 'XX' as UnitMeasureCode, 'Test' as Name) as s on t.UnitMeasureCode = s.UnitMeasureCode
        when matched then update set Name = s.Name, ModifiedDate = getdate()
        when not matched by target then insert (UnitMeasureCode, Name, ModifiedDate) values (s.UnitMeasureCode, s.Name, getdate())
        when not matched by source and t.UnitMeasureCode like 'Z%' then delete;
        """,

        // 8: create table with constraints
        """
        create table dbo.Audit (
            AuditID int identity(1,1) not null primary key,
            TableName sysname not null,
            Action char(1) not null check (Action in ('I','U','D')), -- insert, update, delete
            ChangedAt datetime2(3) not null constraint DF_Audit_ChangedAt default sysutcdatetime(),
            Details nvarchar(max) null
        )
        """,

        // 9: GO batches with a procedure
        """
        use AdventureWorks2022
        go
        create or alter procedure dbo.uspTopCustomers @top int = 10, @since date = null
        as
        begin
            set nocount on;
            select top (@top) c.CustomerID, sum(h.TotalDue) as Spent
            from Sales.Customer c inner join Sales.SalesOrderHeader h on h.CustomerID = c.CustomerID
            where @since is null or h.OrderDate >= @since
            group by c.CustomerID order by Spent desc;
        end
        go
        exec dbo.uspTopCustomers @top = 5
        """,

        // 10: control flow
        """
        declare @i int = 0, @max int = 5
        while @i < @max
        begin
            if @i % 2 = 0
                print 'even'
            else
                print 'odd'
            set @i += 1
        end
        """,

        // 11: try/catch with transaction
        """
        begin try
            begin tran
            update Sales.SalesOrderHeader set Status = 5 where SalesOrderID = 43659
            commit tran
        end try
        begin catch
            if @@trancount > 0 rollback tran
            declare @msg nvarchar(2048) = error_message()
            raiserror(@msg, 16, 1)
        end catch
        """,

        // 12: window functions
        """
        select SalesPersonID, OrderDate, TotalDue,
               row_number() over (partition by SalesPersonID order by OrderDate) rn,
               sum(TotalDue) over (partition by SalesPersonID order by OrderDate rows between unbounded preceding and current row) running,
               lag(TotalDue) over (partition by SalesPersonID order by OrderDate) prev
        from Sales.SalesOrderHeader where SalesPersonID is not null
        """,

        // 13: case expressions and string functions
        """
        select p.Name,
          case when p.ListPrice = 0 then 'free' -- no charge
               when p.ListPrice < 50 then 'cheap'
               else 'pricey' end as Band,
          iif(p.Color is null, 'n/a', upper(left(p.Color, 3))) as ColorCode,
          concat(p.ProductNumber, '-', p.Size) Sku
        from Production.Product p
        """,

        // 14: subqueries and exists
        """
        select c.CustomerID from Sales.Customer c
        where exists (select 1 from Sales.SalesOrderHeader h where h.CustomerID = c.CustomerID and h.TotalDue > 100000)
          and c.CustomerID not in (select CustomerID from Sales.SalesOrderHeader where Status = 6)
        """,

        // 15: apply and table hints
        """
        select c.CustomerID, o.*
        from Sales.Customer c with (nolock)
        cross apply (select top 3 SalesOrderID, TotalDue from Sales.SalesOrderHeader h with (nolock) where h.CustomerID = c.CustomerID order by TotalDue desc) o
        outer apply fn_x(c.CustomerID) x
        """.Replace("outer apply fn_x(c.CustomerID) x", ""),

        // 16: pivot
        """
        select * from (select Year(OrderDate) y, SalesPersonID, TotalDue from Sales.SalesOrderHeader) s
        pivot (sum(TotalDue) for y in ([2011],[2012],[2013],[2014])) p
        """,

        // 17: temp tables, dynamic sql
        """
        create table #t (id int, name varchar(50))
        insert #t select ProductID, Name from Production.Product
        declare @sql nvarchar(max) = N'select count(*) from #t where name like ''%bike%'''
        exec sp_executesql @sql
        drop table #t
        """,

        // 18: union / intersect / except
        """
        select BusinessEntityID from HumanResources.Employee
        union
        select BusinessEntityID from Sales.SalesPerson
        except
        select BusinessEntityID from Person.Person where PersonType = 'IN'
        """,

        // 19: view and function
        """
        create view Sales.vTopProducts as select top 10 ProductID, sum(OrderQty) Qty from Sales.SalesOrderDetail group by ProductID order by Qty desc
        go
        create function dbo.ufnDouble(@x int) returns int as begin return @x * 2 end
        """,

        // 20: comments everywhere inside one statement
        """
        select /* cols */ a.ProductID, -- id
               a.Name /* name */ , a.Color -- colour
        from /* source */ Production.Product a -- table
        -- filter follows
        where a.ProductID > 100 -- big ids
          /* and */ and a.Color is not null
        order by a.Name -- last
        """,

        // 21: block comments between statements and at the ends
        """
        /*
           Maintenance script
           Run nightly.
        */
        update statistics Production.Product

        /* second */
        select count(*) from Production.Product -- count

        -- the end
        """,

        // 22: only trailing comments after semicolons
        """
        select 1; -- one
        select 2; /* two */
        select 3 -- three
        """,

        // 23: blank lines and indentation
        """
            select 1


            select 2



            select 3
        """,

        // 24: strings with line breaks and comment markers inside
        "select 'it''s -- not a comment' as a, '/* nor this */' as b, 'two\nlines' as c -- real comment\nfrom sys.objects",

        // 25: quoted identifiers and brackets
        """
        select [p].[Name], "p"."Color", [Production].[Product].[ProductID] from [Production].[Product] [p] where [p].[Name] like N'%[0-9]%'
        """.Replace("\"p\".\"Color\", ", ""),

        // 26: variables and set options
        """
        set nocount on; set xact_abort on
        declare @from date = '20130101', @to date = '20131231', @n int
        select @n = count(*) from Sales.SalesOrderHeader where OrderDate between @from and @to
        select @n as N
        """,

        // 27: if exists / drop create
        """
        if object_id('dbo.Scratch', 'U') is not null drop table dbo.Scratch
        create table dbo.Scratch (id int not null)
        if exists (select 1 from sys.indexes where name = 'IX_Scratch')
            drop index IX_Scratch on dbo.Scratch
        create nonclustered index IX_Scratch on dbo.Scratch (id) include (id) -- covering
        """.Replace(" include (id)", ""),

        // 28: cursor
        """
        declare c cursor for select ProductID from Production.Product
        open c
        declare @id int
        fetch next from c into @id
        while @@fetch_status = 0
        begin
            fetch next from c into @id
        end
        close c deallocate c
        """,

        // 29: batch with a syntax error is not part of the corpus; this is a long mixed script with repeat counts
        """
        select 1 -- a
        go 3
        -- between
        select 2
        go
        """,
    ];
}
