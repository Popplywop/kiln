DECLARE @total money = 0, @n int = 0, @id int;

CREATE TABLE #orders (id int, amount money);
INSERT INTO #orders
SELECT TOP (3) SalesOrderID, TotalDue
FROM Sales.SalesOrderHeader ORDER BY TotalDue DESC;

WHILE @n < 3
BEGIN
    SELECT TOP (1) @id = id, @total += amount FROM #orders ORDER BY id;
    DELETE FROM #orders WHERE id = @id;
    SET @n += 1;
END
