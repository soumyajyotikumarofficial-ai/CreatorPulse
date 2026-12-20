# CreatorPulse AI

CreatorPulse AI is a local-first personal social media intelligence application for Instagram and YouTube creators.

## Quick start

### Docker
```bash
docker compose up --build
```

Frontend: http://localhost:4200  
Backend: http://localhost:5078  
AI service: http://localhost:8000  

### Development
- Backend: `dotnet run --project backend/src/CreatorPulse.API`
- Frontend: `cd frontend/creatorpulse-web && npm install && npm start`
- AI: `cd ai-service && python -m pip install -r requirements.txt && python -m uvicorn app.main:app --reload --port 8000`

The demo requires no credentials and clearly labels all data as simulated.
