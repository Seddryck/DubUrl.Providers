CREATE TABLE Customer (CustomerId INTEGER PRIMARY KEY, FullName VARCHAR(50), BirthDate TIMESTAMP);
INSERT INTO Customer VALUES
    (1, 'Nikola Tesla', '1856-07-10'),
    (2, 'Albert Einstein', '1879-03-14'),
    (3, 'John von Neumann', '1903-12-28'),
    (4, 'Alan Turing', '1912-06-23'),
    (5, 'Linus Torvalds', '1969-12-28');
CREATE TABLE EmptyCustomer AS SELECT * FROM Customer WHERE FALSE;
