namespace SalesDW.Generator
{
    public class BaselineHashes
    {
        private int _customers;

        private int _orderDetails;

        private int _orders;

        private int _products;

        public int Customers
        {
            get
            {
                return _customers;
            }

            set
            {
                _customers = value;
            }
        }

        public int OrderDetails
        {
            get
            {
                return _orderDetails;
            }

            set
            {
                _orderDetails = value;
            }
        }

        public int Orders
        {
            get
            {
                return _orders;
            }

            set
            {
                _orders = value;
            }
        }

        public int Products
        {
            get
            {
                return _products;
            }

            set
            {
                _products = value;
            }
        }

        public static bool Equal(BaselineHashes baseline1, BaselineHashes baseline2)
        {
            return baseline1.Customers == baseline2.Customers &&
                   baseline1.OrderDetails == baseline2.OrderDetails &&
                   baseline1.Orders == baseline2.Orders &&
                   baseline1.Products == baseline2.Products;
        }
    }
}
