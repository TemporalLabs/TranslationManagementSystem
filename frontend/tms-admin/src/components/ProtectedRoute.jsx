import { Navigate, useLocation } from 'react-router-dom'
import { isAuthenticated } from '../utils/auth'

function ProtectedRoute({ children }) {
  const location = useLocation()

  if (!isAuthenticated()) {
    return <Navigate to="/tms-login" replace state={{ from: location }} />
  }

  return children
}

export default ProtectedRoute
