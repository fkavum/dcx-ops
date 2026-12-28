-- A small shop. @factor: how much of it there is; @today: the newest order is from then. Loaded by up.sh into the three databases of the demo.
SET SESSION cte_max_recursion_depth = 20000;
SET NAMES utf8mb4;

CREATE TABLE schema_migrations (version VARCHAR(40) PRIMARY KEY, applied_at DATETIME NOT NULL) ENGINE=InnoDB;
CREATE TABLE categories (id INT PRIMARY KEY AUTO_INCREMENT, slug VARCHAR(40) NOT NULL UNIQUE, name VARCHAR(80) NOT NULL) ENGINE=InnoDB;
CREATE TABLE products (
  id INT PRIMARY KEY AUTO_INCREMENT, category_id INT NOT NULL, sku VARCHAR(20) NOT NULL UNIQUE, name VARCHAR(120) NOT NULL,
  price DECIMAL(8,2) NOT NULL, stock INT NOT NULL DEFAULT 0, description TEXT NULL, attributes JSON NULL, created_at DATETIME NOT NULL,
  FOREIGN KEY (category_id) REFERENCES categories (id)
) ENGINE=InnoDB;
CREATE TABLE users (
  id INT PRIMARY KEY AUTO_INCREMENT, email VARCHAR(120) NOT NULL UNIQUE, full_name VARCHAR(80) NOT NULL, country CHAR(2) NOT NULL,
  newsletter TINYINT(1) NOT NULL DEFAULT 0, last_login_at DATETIME NULL, created_at DATETIME NOT NULL
) ENGINE=InnoDB;
CREATE TABLE orders (
  id INT PRIMARY KEY AUTO_INCREMENT, user_id INT NOT NULL, status ENUM('new','paid','shipped','delivered','cancelled') NOT NULL,
  total DECIMAL(10,2) NOT NULL DEFAULT 0, voucher VARCHAR(20) NULL, created_at DATETIME NOT NULL,
  KEY user_created (user_id, created_at), FOREIGN KEY (user_id) REFERENCES users (id)
) ENGINE=InnoDB AUTO_INCREMENT=48001;
CREATE TABLE order_items (
  id INT PRIMARY KEY AUTO_INCREMENT, order_id INT NOT NULL, product_id INT NOT NULL, quantity INT NOT NULL, unit_price DECIMAL(8,2) NOT NULL,
  FOREIGN KEY (order_id) REFERENCES orders (id), FOREIGN KEY (product_id) REFERENCES products (id)
) ENGINE=InnoDB;
CREATE TABLE vouchers (code VARCHAR(20) PRIMARY KEY, percent INT NOT NULL, valid_until DATE NULL, used INT NOT NULL DEFAULT 0) ENGINE=InnoDB;

INSERT INTO schema_migrations VALUES ('0001_first_tables','2026-01-12 09:00:00'),('0002_vouchers','2026-03-02 10:15:00'),('0003_product_attributes','2026-06-18 14:40:00'),('0004_newsletter','2026-10-05 08:30:00');
INSERT INTO categories (slug, name) VALUES ('outdoor','Outdoor'),('home','Home & Living'),('clothing','Clothing'),('kitchen','Kitchen'),('office','Office');
INSERT INTO vouchers VALUES ('WELCOME10',10,NULL,212),('SUMMER26',20,'2026-08-31',540),('BLACKFRIDAY',30,'2026-11-30',1204),('SORRY5',5,NULL,17);

INSERT INTO products (category_id, sku, name, price, stock, description, attributes, created_at)
WITH RECURSIVE n AS (SELECT 0 i UNION ALL SELECT i + 1 FROM n WHERE i < 79)
SELECT 1 + i MOD 5, CONCAT('ACM-', LPAD(1000 + i * 7, 5, '0')),
  CONCAT(ELT(1 + i DIV 10, 'Classic', 'Light', 'Nordic', 'Compact', 'Everyday', 'Travel', 'Oak', 'Recycled'), ' ',
         ELT(1 + i MOD 10, 'Rain Jacket', 'Desk Lamp', 'Wool Beanie', 'Ceramic Mug', 'Notebook', 'Trail Shoe', 'Linen Cushion', 'Canvas Tote', 'Steel Bottle', 'Pen Holder')),
  9.9 + (i * 37 MOD 140), i * 53 MOD 180, IF(i MOD 9 = 4, NULL, 'Made to last. Free returns within 30 days.'),
  JSON_OBJECT('colour', ELT(1 + i MOD 4, 'sand', 'forest', 'ink', 'clay'), 'weight_g', 120 + i * 11), '2026-01-15 09:00:00' + INTERVAL i DAY
FROM n;

INSERT INTO users (email, full_name, country, newsletter, last_login_at, created_at)
WITH RECURSIVE n AS (SELECT 0 i UNION ALL SELECT i + 1 FROM n WHERE i < 60 * @factor - 1),
named AS (SELECT i, ELT(1 + i MOD 16, 'Ada','Ben','Clara','David','Elif','Finn','Grace','Hugo','Ines','Jonas','Kemal','Lena','Marco','Nora','Oscar','Petra') f,
  ELT(1 + (i * 7 + i DIV 16) MOD 15, 'Berg','Costa','Demir','Evans','Fischer','Garcia','Hansen','Ito','Jansen','Kaya','Lindholm','Moreau','Novak','Olsen','Price') l FROM n)
SELECT CONCAT(LOWER(f), '.', LOWER(l), i + 1, '@example.com'), CONCAT(f, ' ', l), ELT(1 + i MOD 7, 'DE','TR','NL','FR','GB','SE','ES'),
  i MOD 3 = 0, IF(i MOD 11 = 5, NULL, @today - INTERVAL (i * 97 MOD 20000) MINUTE), '2026-02-01 08:00:00' + INTERVAL (i * 311 MOD 400000) MINUTE
FROM named;

INSERT INTO orders (user_id, status, voucher, created_at)
WITH RECURSIVE n AS (SELECT 0 i UNION ALL SELECT i + 1 FROM n WHERE i < 180 * @factor - 1)
SELECT 1 + (i * 17 MOD (60 * @factor)),
  CASE WHEN 180 * @factor - i < 12 THEN ELT(1 + i MOD 2, 'new', 'paid') WHEN i MOD 13 = 6 THEN 'cancelled' WHEN 180 * @factor - i < 40 THEN 'shipped' ELSE 'delivered' END,
  ELT(1 + i MOD 12, 'WELCOME10', NULL, NULL, NULL, 'SUMMER26'), @today - INTERVAL ((180 * @factor - i) * 47 + i * 13 MOD 40) MINUTE
FROM n;

INSERT INTO order_items (order_id, product_id, quantity, unit_price)
SELECT o.id, p.id, 1 + (o.id + p.id) MOD 3, p.price FROM orders o JOIN products p ON p.id IN (1 + o.id * 7 MOD 80, 1 + o.id * 31 MOD 80, IF(o.id MOD 3 = 0, 1 + o.id * 11 MOD 80, 0));
UPDATE orders o JOIN (SELECT order_id, SUM(quantity * unit_price) total FROM order_items GROUP BY order_id) s ON s.order_id = o.id SET o.total = s.total;

CREATE VIEW daily_sales AS SELECT DATE(created_at) AS day, COUNT(*) AS orders, SUM(total) AS revenue FROM orders WHERE status <> 'cancelled' GROUP BY DATE(created_at);
CREATE TRIGGER orders_no_negative BEFORE UPDATE ON orders FOR EACH ROW SET NEW.total = GREATEST(NEW.total, 0);
CREATE PROCEDURE top_products(IN how_many INT)
  SELECT p.name, SUM(i.quantity) AS sold FROM order_items i JOIN products p ON p.id = i.product_id GROUP BY p.id, p.name ORDER BY sold DESC LIMIT how_many;
ANALYZE TABLE categories, products, users, orders, order_items, vouchers;
