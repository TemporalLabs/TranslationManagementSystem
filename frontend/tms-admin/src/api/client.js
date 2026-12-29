import axios from 'axios'
import { getToken, clearToken } from '../utils/auth'
import { API_CONFIG } from '../config/apiConfig'

const api = axios.create({
  baseURL: `${API_CONFIG.TMS_BASE}/api`,
})

api.interceptors.request.use((config) => {
  const token = getToken()
  if (token) {
    config.headers.Authorization = `Bearer ${token}`
  }
  return config
})

api.interceptors.response.use(
  (response) => response,
  (error) => {
    if (error?.response?.status === 401) {
      clearToken()
    }
    return Promise.reject(error)
  },
)

export default api
