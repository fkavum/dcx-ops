#!/usr/bin/env bash
# Really asks the database of the environment it runs on.
. "$(dirname "$0")/lib.sh"
where="$(hostname)"
step "Sales of the last days on $where"
docker exec -e MYSQL_PWD="acme-demo-$where" "dcxdemo-$where-mysql" mysql -uroot -t acme_shop -e 'SELECT * FROM daily_sales ORDER BY day DESC LIMIT 7; CALL top_products(5)'
