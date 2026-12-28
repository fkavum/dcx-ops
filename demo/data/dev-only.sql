-- What dev has and the others do not yet, so that Compare finds something.
CREATE TABLE reviews (id INT PRIMARY KEY AUTO_INCREMENT, product_id INT NOT NULL, user_id INT NOT NULL, stars TINYINT NOT NULL, body VARCHAR(400) NULL, created_at DATETIME NOT NULL) ENGINE=InnoDB;
INSERT INTO reviews (product_id, user_id, stars, body, created_at)
  SELECT 1 + o.id MOD 80, o.user_id, 3 + o.id MOD 3, ELT(1 + o.id MOD 4, 'Exactly as in the pictures.', 'Good quality, quick delivery.', NULL, 'Would buy it again.'), o.created_at + INTERVAL 3 DAY FROM orders o WHERE o.id MOD 4 = 0;
INSERT INTO schema_migrations VALUES ('0005_reviews', '2026-12-14 11:20:00');
UPDATE products SET price = price - 2 WHERE id IN (3, 17, 42);
