-- Run after a load test: every row returned is an invariant violation (expect zero rows).
SELECT 'driver over capacity' AS violation, id::text FROM drivers WHERE active_assignment_count > maximum_capacity
UNION ALL
SELECT 'order with >1 active assignment', order_id::text FROM assignments WHERE status = 'Active' GROUP BY order_id HAVING count(*) > 1
UNION ALL
SELECT 'driver counter drift', d.id::text FROM drivers d
  LEFT JOIN (SELECT driver_id, count(*) c FROM assignments WHERE status = 'Active' GROUP BY driver_id) a ON a.driver_id = d.id
  WHERE d.active_assignment_count <> coalesce(a.c, 0)
UNION ALL
SELECT 'active order without active assignment', o.id::text FROM orders o
  WHERE o.status IN ('Assigned','EnRouteToPickup','PickedUp','InTransit')
    AND NOT EXISTS (SELECT 1 FROM assignments a WHERE a.order_id = o.id AND a.status = 'Active');
