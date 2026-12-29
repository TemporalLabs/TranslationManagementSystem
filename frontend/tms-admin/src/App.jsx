import { Navigate, Route, Routes } from 'react-router-dom'
import LoginPage from './pages/LoginPage'
import TranslationsPage from './pages/TranslationsPage'
import ProtectedRoute from './components/ProtectedRoute'

function App() {
  return (
    <Routes>
      <Route path="/tms-login" element={<LoginPage />} />
      <Route path="/login" element={<Navigate to="/tms-login" replace />} />
      <Route
        path="/admin/translations"
        element={
          <ProtectedRoute>
            <TranslationsPage />
          </ProtectedRoute>
        }
      />
      <Route path="*" element={<Navigate to="/admin/translations" replace />} />
    </Routes>
  )
}

export default App
